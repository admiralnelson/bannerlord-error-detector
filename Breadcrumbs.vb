Imports System.Diagnostics
Imports System.Reflection
Imports HarmonyLib
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Party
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

    ''' <summary>Patched method -> label, e.g. "Event OnHeroKilled", "Action KillCharacterAction.ApplyByMurder".</summary>
    Private ReadOnly labels As New Dictionary(Of MethodBase, String)
    ''' <summary>Patched Agent methods: recorded for the player's agent only. A set lookup instead of a string test per call.</summary>
    Private ReadOnly playerOnly As New HashSet(Of MethodBase)

    Private ReadOnly KeptTicks As New HashSet(Of String) From {"HourlyTick", "DailyTick", "WeeklyTick"}
    Private ReadOnly NoisyEvents As New HashSet(Of String) From {
        "OnPartyVisibilityChanged", "OnPartySizeChanged", "OnPlayerBodyPropertiesChanged",
        "OnMobilePartyNavigationStateChanged", "OnMobilePartyRaftStateChanged", "OnClanInfluenceChanged"}
    Private ReadOnly NoisyActions As New HashSet(Of String) From {
        "GiveGoldAction", "ChangeClanInfluenceAction", "GainKingdomInfluenceAction", "GainRenownAction",
        "ChangeRelationAction", "ChangeCrimeRatingAction", "IncreaseSettlementHealthAction"}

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
            Return labels.Count > 0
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

    ''' <summary>Patches the recorded methods. Called once from Patches.InitPatch.</summary>
    Public Sub Install(harmony As Harmony)
        If Not RecordBreadcrumbs Then Exit Sub
        Dim watch = Stopwatch.StartNew()
        Dim prefix As New HarmonyMethod(AccessTools.Method(GetType(Breadcrumbs), NameOf(RecordPrefix)))
        Dim patched = 0
        For Each target In FindTargets()
            Try
                harmony.Patch(target.Key, prefix:=prefix)
                labels(target.Key) = target.Value
                If target.Value.StartsWith(PlayerLabelPrefix) Then playerOnly.Add(target.Key)
                patched += 1
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: breadcrumb patch failed for " & target.Value & ": " & ex.Message)
            End Try
        Next
        Console.WriteLine("BetterExceptionWindow: breadcrumbs on " & patched & " campaign events and actions (" & watch.ElapsedMilliseconds & " ms)")
    End Sub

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
        Try
            If Not RecordBreadcrumbs Then Exit Sub ' switched off at runtime
            Dim label As String = Nothing
            If Not labels.TryGetValue(__originalMethod, label) Then Exit Sub
            ' Agent methods: only the player's agent, not every soldier on the field.
            If playerOnly.Contains(__originalMethod) AndAlso Not (TypeOf __instance Is Agent AndAlso DirectCast(__instance, Agent).IsMainAgent) Then Exit Sub
            Add(label, __args)
        Catch
        End Try
    End Sub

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
            Dim obj = TryCast(arg, MBObjectBase)
            If obj IsNot Nothing Then Return obj.StringId
            Dim party = TryCast(arg, PartyBase)
            If party IsNot Nothing Then Return If(party.MobileParty?.StringId, party.Settlement?.StringId, "party")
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

    Private Function Shorten(text As String) As String
        Return If(text.Length > 40, text.Substring(0, 40) & "...", text)
    End Function
End Module
