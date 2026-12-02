Imports System.Diagnostics
Imports System.Reflection
Imports System.Text
Imports System.Threading
Imports HarmonyLib
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.Library
Imports TaleWorlds.MountAndBlade
Imports TaleWorlds.ObjectSystem

''' <summary>
''' The last campaign events and actions before an exception, with the objects they were about (hero, party,
''' settlement, clan...). A NullReferenceException does not say which object was null; the breadcrumbs name the
''' candidates.
''' Records CampaignEventDispatcher.On* (plus the global hourly/daily/weekly ticks) and the public static Apply*
''' methods of TaleWorlds.CampaignSystem.Actions. Per-party/per-settlement ticks and very frequent events/actions
''' are left out: they would flood the buffer and cost time on hot paths.
''' The prefix only stores references; text is built when a report needs it.
''' </summary>
Public Module Breadcrumbs
    Private Const Capacity As Integer = 200

    Private Structure Entry
        ''' <summary>UTC (DateTime.UtcNow is much cheaper than DateTime.Now); shown in local time.</summary>
        Public Time As DateTime
        Public Name As String
        Public Args As Object()
        ''' <summary>How many consecutive calls this entry stands for (Time and Args are from the last one).</summary>
        Public Repeat As Integer
    End Structure

    Private ReadOnly entries(Capacity - 1) As Entry
    Private nextIndex As Integer = 0
    Private filled As Integer = 0
    Private ReadOnly gate As New Object()

    ''' <summary>One hooked method: its label and how much the hook has cost so far (for bew.breadcrumb_stats).</summary>
    Private NotInheritable Class Target
        ''' <summary>e.g. "Event OnHeroKilled", "Action KillCharacterAction.ApplyByMurder".</summary>
        Public Label As String
        ''' <summary>Agent methods: recorded for the player's agent only.</summary>
        Public PlayerOnly As Boolean
        ''' <summary>Every prefix call, recorded or not.</summary>
        Public Calls As Long
        ''' <summary>Stopwatch ticks spent inside the prefix.</summary>
        Public Ticks As Long
        ''' <summary>Calls made from a thread other than the game thread (parallel ticks): these contend for the buffer lock.</summary>
        Public WorkerCalls As Long
    End Class

    Private ReadOnly targets As New Dictionary(Of MethodBase, Target)
    ''' <summary>Stopwatch timestamp of the end of Install, the start of the statistics.</summary>
    Private installedAt As Long

    Private ReadOnly KeptTicks As New HashSet(Of String) From {"HourlyTick", "DailyTick", "WeeklyTick"}
    Private ReadOnly NoisyEvents As New HashSet(Of String) From {
        "OnPartyVisibilityChanged", "OnPartySizeChanged", "OnPlayerBodyPropertiesChanged",
        "OnMobilePartyNavigationStateChanged", "OnMobilePartyRaftStateChanged", "OnClanInfluenceChanged",
        "OnHeroOrPartyTradedGold", "OnItemProduced", "OnItemConsumed", "OnCheckForIssue", "OnCaravanTransactionCompleted",
        "OnPartyConsumedFood", "OnBeforeSettlementEntered", "OnAfterSettlementEntered", "OnTroopRecruited", "OnHeroGetsBusy",
        "OnMercenaryNumberChangedInTown", "OnMapInteractableCreated", "OnHeroTeleportationRequested"}
    Private ReadOnly NoisyActions As New HashSet(Of String) From {
        "GiveGoldAction", "ChangeClanInfluenceAction", "GainKingdomInfluenceAction", "GainRenownAction",
        "ChangeRelationAction", "ChangeCrimeRatingAction", "IncreaseSettlementHealthAction", "SellItemsAction"}

    ''' <summary>
    ''' Discrete mission events: mode and state changes, deployment, retreat/surrender/end, behaviours added or removed
    ''' mid-battle (mods often add their systems this way), objects used or destroyed, agent interactions, formation
    ''' captains, agents removed/fleeing/panicking (bursts are folded). Per-hit, per-missile and per-tick calls are not
    ''' recorded.
    ''' </summary>
    Private ReadOnly MissionEvents As New HashSet(Of String) From {
        "SetMissionMode", "OnSceneCreated", "OnMissionStateActivate", "OnMissionStateDeactivate", "OnMissionStateFinalize",
        "OnDeploymentPlanMade", "OnDeploymentFinished", "OnAfterDeploymentFinished", "OnInitialSpawnCompleted",
        "RetreatMission", "SurrenderMission", "OnEndMissionRequest", "EndMission", "OnEndMissionResult",
        "AddMissionBehavior", "RemoveMissionBehavior", "OnObjectDisabled", "OnObjectUsed", "OnObjectStoppedBeingUsed",
        "OnAgentInteraction", "OnFormationCaptainChanged", "OnAgentRemoved", "OnAgentFleeing", "OnAgentPanicked"}

    ''' <summary>
    ''' What the player's own agent did: wield/sheath/switch weapons, drop or pick up items, use objects, mount, die.
    ''' Recorded only for the main agent (see RecordPrefix); these methods are not called every frame.
    ''' </summary>
    Private ReadOnly PlayerActions As New HashSet(Of String) From {
        "TryToWieldWeaponInSlot", "TryToSheathWeaponInHand", "WieldNextWeapon", "DropItem", "OnItemPickup",
        "UseGameObject", "StopUsingGameObject", "EquipWeaponWithNewEntity", "Mount", "Die"}
    Private Const PlayerLabelPrefix As String = "Player "

    ''' <summary>True once the hooks are in place (they are only added at startup).</summary>
    Public ReadOnly Property IsInstalled As Boolean
        Get
            Return targets.Count > 0
        End Get
    End Property

    ''' <summary>Called when the option is switched off at runtime: recording stops now; the hooks go away on restart.</summary>
    Public Sub Clear()
        SyncLock gate
            Array.Clear(entries, 0, Capacity)
            nextIndex = 0
            filled = 0
        End SyncLock
    End Sub

    ''' <summary>Patches the recorded methods, once. Called through Patches.InstallBreadcrumbs, after the game data is loaded.</summary>
    Public Sub Install(harmony As Harmony)
        If Not RecordBreadcrumbs OrElse IsInstalled Then Exit Sub
        Dim watch = Stopwatch.StartNew()
        Dim prefix As New HarmonyMethod(AccessTools.Method(GetType(Breadcrumbs), NameOf(RecordPrefix)))
        Dim patched = 0
        For Each target In FindTargets()
            Try
                harmony.Patch(target.Key, prefix:=prefix)
                targets(target.Key) = New Target With {.Label = target.Value, .PlayerOnly = target.Value.StartsWith(PlayerLabelPrefix)}
                patched += 1
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: breadcrumb patch failed for " & target.Value & ": " & ex.Message)
            End Try
        Next
        Dim argsOnly = InstallInFlight(harmony)
        installedAt = Stopwatch.GetTimestamp()
        Console.WriteLine("BetterExceptionWindow: breadcrumbs on " & patched & " campaign, mission and player methods, event arguments only on " &
                          argsOnly & " more (" & watch.ElapsedMilliseconds & " ms)")
    End Sub

    ''' <summary>Slot per CampaignEventDispatcher method, for <see cref="InFlightArgs"/>. Filled once in Install, then only read.</summary>
    Private ReadOnly dispatcherSlots As New Dictionary(Of MethodBase, Integer)
    Private Const MaxInFlightArgs As Integer = 3
    ''' <summary>Per thread (parallel ticks): the last arguments each dispatcher method was called with on this thread.</summary>
    <ThreadStatic> Private slotArgs As Object(,)
    <ThreadStatic> Private slotCounts As Integer()

    ''' <summary>
    ''' Every CampaignEventDispatcher method gets a slot with the arguments of its last call on each thread, so an
    ''' exception that unwinds through one can name what the event was about ("QuarterDailyPartyTick(garrison_party_1)").
    ''' The recorded events fill it from RecordPrefix. The ones left out of the breadcrumbs (per-party and
    ''' per-settlement ticks, noisy events) get a lighter prefix that only stores references: no buffer, no lock, no
    ''' text. Only leading reference-type parameters are kept, at most 3. Returns how many methods got that prefix.
    ''' </summary>
    Private Function InstallInFlight(harmony As Harmony) As Integer
        Dim flags = BindingFlags.Public Or BindingFlags.Instance Or BindingFlags.DeclaredOnly
        Dim methods = GetType(CampaignEventDispatcher).GetMethods(flags).
            Where(Function(m) m.ReturnType Is GetType(Void) AndAlso Not m.IsSpecialName AndAlso Not m.IsGenericMethodDefinition).ToList()
        For Each method In methods
            dispatcherSlots(method) = dispatcherSlots.Count
        Next
        Dim patched = 0
        For Each method In methods
            If targets.ContainsKey(method) Then Continue For ' recorded: RecordPrefix stores the arguments
            Dim arity = 0
            For Each parameter In method.GetParameters()
                If arity = MaxInFlightArgs OrElse parameter.ParameterType.IsValueType OrElse parameter.ParameterType.IsByRef Then Exit For
                arity += 1
            Next
            If arity = 0 Then Continue For
            Try
                Dim prefix As New HarmonyMethod(AccessTools.Method(GetType(Breadcrumbs), "InFlightPrefix" & arity))
                harmony.Patch(method, prefix:=prefix)
                targets(method) = New Target With {.Label = "Arguments " & method.Name}
                patched += 1
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: event argument patch failed for " & method.Name & ": " & ex.Message)
            End Try
        Next
        Return patched
    End Function

    Private Sub InFlightPrefix1(__originalMethod As MethodBase, __0 As Object)
        InFlightStore(__originalMethod, __0, Nothing, Nothing, 1)
    End Sub

    Private Sub InFlightPrefix2(__originalMethod As MethodBase, __0 As Object, __1 As Object)
        InFlightStore(__originalMethod, __0, __1, Nothing, 2)
    End Sub

    Private Sub InFlightPrefix3(__originalMethod As MethodBase, __0 As Object, __1 As Object, __2 As Object)
        InFlightStore(__originalMethod, __0, __1, __2, 3)
    End Sub

    ''' <summary>The arguments-only prefix. Must never throw.</summary>
    Private Sub InFlightStore(method As MethodBase, a0 As Object, a1 As Object, a2 As Object, count As Integer)
        Dim started = Stopwatch.GetTimestamp()
        Dim target As Target = Nothing
        Try
            If Not RecordBreadcrumbs Then Exit Sub
            StoreInFlight(method, a0, a1, a2, count)
            targets.TryGetValue(method, target)
        Catch
        Finally
            If target IsNot Nothing Then
                Interlocked.Increment(target.Calls)
                Interlocked.Add(target.Ticks, Stopwatch.GetTimestamp() - started)
                If Not ExceptionContext.IsMainThread Then Interlocked.Increment(target.WorkerCalls)
            End If
        End Try
    End Sub

    Private Sub StoreInFlight(method As MethodBase, a0 As Object, a1 As Object, a2 As Object, count As Integer)
        Dim slot As Integer
        If Not dispatcherSlots.TryGetValue(method, slot) Then Exit Sub
        If slotArgs Is Nothing Then
            slotArgs = New Object(dispatcherSlots.Count - 1, MaxInFlightArgs - 1) {}
            slotCounts = New Integer(dispatcherSlots.Count - 1) {}
        End If
        slotArgs(slot, 0) = a0
        slotArgs(slot, 1) = a1
        slotArgs(slot, 2) = a2
        slotCounts(slot) = count
    End Sub

    ''' <summary>
    ''' The arguments of the last call of a CampaignEventDispatcher method on this thread, or Nothing. Called while an
    ''' exception unwinds through that method, on the same thread, this is the event that was running.
    ''' </summary>
    Public Function InFlightArgs(method As MethodBase) As Object()
        Dim slot As Integer
        If method Is Nothing OrElse slotArgs Is Nothing OrElse Not dispatcherSlots.TryGetValue(method, slot) Then Return Nothing
        Dim count = slotCounts(slot)
        If count = 0 Then Return Nothing
        Dim result(count - 1) As Object
        For i = 0 To count - 1
            result(i) = slotArgs(slot, i)
        Next
        Return result
    End Function

    ''' <summary>"garrison_party_1, Lancaster_town" for a report.</summary>
    Public Function DescribeArgs(args As Object()) As String
        Return FormatArgs(args)
    End Function

    Private Iterator Function FindTargets() As IEnumerable(Of KeyValuePair(Of MethodBase, String))
        Dim flags = BindingFlags.Public Or BindingFlags.Instance Or BindingFlags.DeclaredOnly
        For Each method In GetType(CampaignEventDispatcher).GetMethods(flags)
            If method.ReturnType IsNot GetType(Void) OrElse method.IsSpecialName Then Continue For
            Dim name = method.Name
            Dim isTick = name.Contains("Tick")
            If isTick AndAlso Not KeptTicks.Contains(name) Then Continue For
            If Not isTick AndAlso Not name.StartsWith("On") Then Continue For
            If NoisyEvents.Contains(name) Then Continue For
            Yield New KeyValuePair(Of MethodBase, String)(method, "Event " & name)
        Next
        For Each method In GetType(Mission).GetMethods(BindingFlags.Public Or BindingFlags.NonPublic Or BindingFlags.Instance Or BindingFlags.DeclaredOnly)
            If Not MissionEvents.Contains(method.Name) OrElse method.IsGenericMethodDefinition Then Continue For
            Yield New KeyValuePair(Of MethodBase, String)(method, "Mission " & method.Name)
        Next
        For Each method In GetType(Agent).GetMethods(BindingFlags.Public Or BindingFlags.Instance Or BindingFlags.DeclaredOnly)
            If Not PlayerActions.Contains(method.Name) OrElse method.IsGenericMethodDefinition Then Continue For
            Yield New KeyValuePair(Of MethodBase, String)(method, PlayerLabelPrefix & method.Name)
        Next
        Dim actionsAssembly = GetType(CampaignEventDispatcher).Assembly
        For Each type In actionsAssembly.GetTypes()
            If type.Namespace <> "TaleWorlds.CampaignSystem.Actions" OrElse Not type.IsClass Then Continue For
            If NoisyActions.Contains(type.Name) Then Continue For
            For Each method In type.GetMethods(BindingFlags.Public Or BindingFlags.Static Or BindingFlags.DeclaredOnly)
                If Not method.Name.StartsWith("Apply") OrElse method.IsGenericMethodDefinition Then Continue For
                Yield New KeyValuePair(Of MethodBase, String)(method, "Action " & type.Name & "." & method.Name)
            Next
        Next
    End Function

    ''' <summary>Harmony prefix on every recorded method. Must never throw.</summary>
    Private Sub RecordPrefix(__instance As Object, __originalMethod As MethodBase, __args As Object())
        Dim started = Stopwatch.GetTimestamp()
        Dim target As Target = Nothing
        Try
            If Not targets.TryGetValue(__originalMethod, target) Then Exit Sub
            If Not RecordBreadcrumbs Then Exit Sub ' switched off at runtime
            ' Agent methods: only the player's agent, not every soldier on the field.
            If target.PlayerOnly AndAlso Not (TypeOf __instance Is Agent AndAlso DirectCast(__instance, Agent).IsMainAgent) Then Exit Sub
            Add(target.Label, __args)
            If __args IsNot Nothing AndAlso __args.Length > 0 AndAlso dispatcherSlots.ContainsKey(__originalMethod) Then
                StoreInFlight(__originalMethod, __args(0), If(__args.Length > 1, __args(1), Nothing), If(__args.Length > 2, __args(2), Nothing),
                              Math.Min(__args.Length, MaxInFlightArgs))
            End If
        Catch
        Finally
            If target IsNot Nothing Then
                Interlocked.Increment(target.Calls)
                Interlocked.Add(target.Ticks, Stopwatch.GetTimestamp() - started)
                If Not ExceptionContext.IsMainThread Then Interlocked.Increment(target.WorkerCalls)
            End If
        End Try
    End Sub

    ''' <summary>bew.breadcrumb_stats [n] — the n most called hooks (default 20).</summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("breadcrumb_stats", "bew")>
    Public Function BreadcrumbStatsCommand(args As List(Of String)) As String
        Dim top = 20
        If args IsNot Nothing AndAlso args.Count > 0 AndAlso Not Integer.TryParse(args(0), top) Then
            Return "Usage: bew.breadcrumb_stats [number of methods to list]"
        End If
        Dim report = StatsReport(Math.Max(1, top))
        Console.WriteLine(report)
        Return report
    End Function

    ''' <summary>
    ''' Text for bew.breadcrumb_stats: how often each hooked method was called since startup and how much time the
    ''' hook took, the most called first. Shows which hooks sit on hot paths in this game and mod list.
    ''' </summary>
    Public Function StatsReport(Optional top As Integer = 20) As String
        If targets.Count = 0 Then Return "Breadcrumbs are not installed (switched off at startup)."
        Dim seconds = Math.Max(0.001, (Stopwatch.GetTimestamp() - installedAt) / CDbl(Stopwatch.Frequency))
        Dim list = targets.Values.Select(Function(t) New With {t.Label, .Calls = Interlocked.Read(t.Calls), .Ticks = Interlocked.Read(t.Ticks), .Worker = Interlocked.Read(t.WorkerCalls)}).ToList()
        Dim totalCalls = list.Sum(Function(t) t.Calls)
        Dim totalMs = list.Sum(Function(t) t.Ticks) * 1000.0 / Stopwatch.Frequency
        Dim sb As New StringBuilder()
        sb.AppendLine(String.Format("Breadcrumb hooks: {0} methods, {1:N0} calls in {2:N0} s ({3:N1}/s), {4:N1} ms inside hooks ({5:N3} ms per second of play). Recording is {6}.",
                                    targets.Count, totalCalls, seconds, totalCalls / seconds, totalMs, totalMs / seconds, If(RecordBreadcrumbs, "on", "off")))
        sb.AppendLine("calls      per s      ms total  avg us  worker  method")
        For Each t In list.OrderByDescending(Function(x) x.Calls).Take(top)
            If t.Calls = 0 Then Exit For
            Dim ms = t.Ticks * 1000.0 / Stopwatch.Frequency
            sb.AppendLine(String.Format("{0,-10:N0} {1,-10:N1} {2,-9:N1} {3,-7:N2} {4,-7:N0} {5}", t.Calls, t.Calls / seconds, ms, ms * 1000.0 / t.Calls, t.Worker, t.Label))
        Next
        Return sb.ToString()
    End Function

    ''' <summary>
    ''' Appends an entry. A call with the same label as the previous entry is folded into it (xN), so a burst such as
    ''' many agents dying in a row takes one slot instead of pushing everything else out of the buffer.
    ''' </summary>
    Private Sub Add(label As String, args As Object())
        SyncLock gate
            Dim last = (nextIndex - 1 + Capacity) Mod Capacity
            If filled > 0 AndAlso ReferenceEquals(entries(last).Name, label) Then
                entries(last).Repeat += 1
                entries(last).Time = DateTime.UtcNow
                entries(last).Args = args
                Exit Sub
            End If
            entries(nextIndex) = New Entry With {.Time = DateTime.UtcNow, .Name = label, .Args = args, .Repeat = 1}
            nextIndex = (nextIndex + 1) Mod Capacity
            If filled < Capacity Then filled += 1
        End SyncLock
    End Sub

    ''' <summary>The recorded entries as text, newest first, at most <paramref name="max"/>.</summary>
    Public Function Snapshot(Optional max As Integer = Capacity) As List(Of String)
        Dim result As New List(Of String)
        Dim copy As Entry()
        Dim count As Integer
        Dim start As Integer
        SyncLock gate
            copy = CType(entries.Clone(), Entry())
            count = filled
            start = nextIndex
        End SyncLock
        For i = 1 To Math.Min(count, max)
            Dim e = copy((start - i + Capacity) Mod Capacity)
            result.Add(e.Time.ToLocalTime().ToString("HH:mm:ss.fff") & " " & e.Name & "(" & FormatArgs(e.Args) & ")" &
                       If(e.Repeat > 1, " x" & e.Repeat, ""))
        Next
        Return result
    End Function

    ''' <summary>
    ''' The arguments of the newest <paramref name="max"/> entries (heroes, parties, settlements...), for the integrity
    ''' check: objects the last campaign events touched are the likely victims of a half-applied action.
    ''' </summary>
    Public Function RecentObjects(Optional max As Integer = 30) As HashSet(Of Object)
        Dim result As New HashSet(Of Object)
        SyncLock gate
            For i = 1 To Math.Min(filled, max)
                Dim args = entries((nextIndex - i + Capacity) Mod Capacity).Args
                If args Is Nothing Then Continue For
                For Each arg In args
                    If arg IsNot Nothing AndAlso Not arg.GetType().IsValueType AndAlso TypeOf arg IsNot String Then result.Add(arg)
                Next
            Next
        End SyncLock
        Return result
    End Function

    Private Function FormatArgs(args As Object()) As String
        If args Is Nothing Then Return ""
        Dim parts As New List(Of String)
        For Each arg In args.Take(5)
            parts.Add(FormatArg(arg))
        Next
        If args.Length > 5 Then parts.Add("...")
        Return String.Join(", ", parts)
    End Function

    Private Function FormatArg(arg As Object) As String
        Try
            If arg Is Nothing Then Return "null"
            ' Checked before MBObjectBase: a MapEvent is one, but its StringId is empty.
            Dim mapEvent = TryCast(arg, MapEvents.MapEvent)
            If mapEvent IsNot Nothing Then
                Return "battle " & mapEvent.EventType.ToString() & " " & PartyId(mapEvent.AttackerSide?.LeaderParty) & " vs " &
                    PartyId(mapEvent.DefenderSide?.LeaderParty) & If(mapEvent.MapEventSettlement Is Nothing, "", " at " & mapEvent.MapEventSettlement.StringId)
            End If
            Dim obj = TryCast(arg, MBObjectBase)
            If obj IsNot Nothing AndAlso Not String.IsNullOrEmpty(obj.StringId) Then Return obj.StringId
            Dim party = TryCast(arg, PartyBase)
            If party IsNot Nothing Then Return PartyId(party)
            Dim agent = TryCast(arg, Agent)
            If agent IsNot Nothing Then Return If(agent.IsMainAgent, "player", "agent " & If(agent.Character?.StringId, agent.Index.ToString()))
            Dim formation = TryCast(arg, Formation)
            If formation IsNot Nothing Then Return "formation " & formation.FormationIndex.ToString()
            If TypeOf arg Is MissionWeapon Then Return "item " & If(DirectCast(arg, MissionWeapon).Item?.StringId, "none")
            Dim spawned = TryCast(arg, SpawnedItemEntity)
            If spawned IsNot Nothing Then Return "item " & If(spawned.WeaponCopy.Item?.StringId, "none")
            If TypeOf arg Is MissionBehavior OrElse TypeOf arg Is UsableMissionObject Then Return arg.GetType().Name
            If TypeOf arg Is String Then Return """" & Shorten(CStr(arg)) & """"
            If arg.GetType().IsPrimitive OrElse arg.GetType().IsEnum Then Return arg.ToString()
            Return arg.GetType().Name
        Catch
            Return "?"
        End Try
    End Function

    ''' <summary>
    ''' The mobile party's or settlement's id. Nested If on purpose: VB's three-argument If(a, b, c) is the ternary
    ''' operator, not a chain of null fallbacks, so If(id1, id2, "party") casts id1 to Boolean and throws.
    ''' </summary>
    Private Function PartyId(party As PartyBase) As String
        If party Is Nothing Then Return "null"
        Return If(party.MobileParty?.StringId, If(party.Settlement?.StringId, "party"))
    End Function

    Private Function Shorten(text As String) As String
        Return If(text.Length > 40, text.Substring(0, 40) & "...", text)
    End Function
End Module
