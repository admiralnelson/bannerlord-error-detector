Imports System.Reflection.Emit
Imports HarmonyLib
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Actions
Imports TaleWorlds.CampaignSystem.MapEvents
Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.CampaignSystem.Settlements
Imports TaleWorlds.Library
Imports TaleWorlds.MountAndBlade

''' <summary>
''' Crash tests for BEW's own features. Lives in the main BEW assembly (loaded at startup) so the console command is
''' registered: the engine collects console commands from the assemblies already loaded, and the MCM UI assembly is
''' loaded later.
''' </summary>
Public Module CrashTests
    ''' <summary>Owner of the hourly listener; ClearListeners removes it by this key.</summary>
    Private ReadOnly HourlyOwner As New Object()
    ''' <summary>The campaign the listener was added to. A non-serialized listener is gone with its campaign.</summary>
    Private hourlyCampaign As WeakReference = Nothing

    ''' <summary>True when the hourly crash test is active in the current campaign.</summary>
    Public ReadOnly Property IsHourlyCrashOn As Boolean
        Get
            Dim current = Campaign.Current
            Return current IsNot Nothing AndAlso hourlyCampaign IsNot Nothing AndAlso hourlyCampaign.Target Is current
        End Get
    End Property

    ''' <summary>
    ''' Throws from an hourly campaign listener on every campaign hour, like a broken mod listener. Tests repeated
    ''' errors, pausing, ignoring, tainted saves and the emergency save. Returns False outside a campaign.
    ''' </summary>
    Public Function SetHourlyCrash(enabled As Boolean) As Boolean
        If Campaign.Current Is Nothing Then Return False
        If enabled = IsHourlyCrashOn Then Return True
        If enabled Then
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(HourlyOwner,
                Sub()
                    Throw New InvalidOperationException("BEW crash test: exception in an hourly campaign listener")
                End Sub)
            hourlyCampaign = New WeakReference(Campaign.Current)
        Else
            CampaignEvents.HourlyTickEvent.ClearListeners(HourlyOwner)
            hourlyCampaign = Nothing
        End If
        Return True
    End Function

    ''' <summary>bew.crash_hourly [on|off] — without an argument it toggles.</summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("crash_hourly", "bew")>
    Public Function CrashHourlyCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim wanted As Boolean
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim().ToLowerInvariant(), "")
        Select Case arg
            Case "" : wanted = Not IsHourlyCrashOn
            Case "on", "1", "true" : wanted = True
            Case "off", "0", "false" : wanted = False
            Case Else : Return "Usage: bew.crash_hourly [on|off]   (no argument toggles)"
        End Select
        SetHourlyCrash(wanted)
        Return If(IsHourlyCrashOn,
                  "Hourly crash test is ON: an exception is thrown on every campaign hour. Turn it off with: bew.crash_hourly off",
                  "Hourly crash test is OFF.")
    End Function

    ''' <summary>Harmony id of the crash test patch: not BEW's own id, so BEW reports it like another mod's patch.</summary>
    Private Const HarmonyCrashId As String = "org.calradia.admiralnelson.betterexceptionwindow.crashtest"
    Private harmonyCrash As Harmony = Nothing

    Public ReadOnly Property IsHourlyHarmonyCrashOn As Boolean
        Get
            Return harmonyCrash IsNot Nothing
        End Get
    End Property

    ''' <summary>
    ''' Patches CampaignEvents.HourlyTick with a transpiler that puts a throw at the start of the method, like a broken
    ''' transpiler of another mod. The exception then comes from the game method's own frame (HourlyTick_PatchN), so
    ''' only the patch owners of that method point to the culprit. The patch is installed only by this command.
    ''' </summary>
    Public Sub SetHourlyHarmonyCrash(enabled As Boolean)
        If enabled = IsHourlyHarmonyCrashOn Then Return
        Dim target = AccessTools.Method(GetType(CampaignEvents), "HourlyTick")
        If enabled Then
            Dim instance As New Harmony(HarmonyCrashId)
            instance.Patch(target, transpiler:=New HarmonyMethod(AccessTools.Method(GetType(CrashTests), NameOf(ThrowingTranspiler))))
            harmonyCrash = instance
        Else
            harmonyCrash.Unpatch(target, HarmonyPatchType.All, HarmonyCrashId)
            harmonyCrash = Nothing
        End If
    End Sub

    Public Function ThrowingTranspiler(instructions As IEnumerable(Of CodeInstruction)) As IEnumerable(Of CodeInstruction)
        Dim result As New List(Of CodeInstruction) From {
            New CodeInstruction(OpCodes.Ldstr, "BEW crash test: exception from code a transpiler put into CampaignEvents.HourlyTick"),
            New CodeInstruction(OpCodes.Newobj, AccessTools.Constructor(GetType(InvalidOperationException), {GetType(String)})),
            New CodeInstruction(OpCodes.Throw)
        }
        result.AddRange(instructions) ' unreachable, keeps the method body valid
        Return result
    End Function

    ''' <summary>bew.crash_hourly_harmony [on|off] - without an argument it toggles.</summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("crash_hourly_harmony", "bew")>
    Public Function CrashHourlyHarmonyCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim wanted As Boolean
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim().ToLowerInvariant(), "")
        Select Case arg
            Case "" : wanted = Not IsHourlyHarmonyCrashOn
            Case "on", "1", "true" : wanted = True
            Case "off", "0", "false" : wanted = False
            Case Else : Return "Usage: bew.crash_hourly_harmony [on|off]   (no argument toggles)"
        End Select
        Try
            SetHourlyHarmonyCrash(wanted)
        Catch ex As Exception
            Return "Could not change the crash test patch: " & ex.Message
        End Try
        Return If(IsHourlyHarmonyCrashOn,
                  "Hourly Harmony crash test is ON: a transpiler (Harmony id " & HarmonyCrashId & ") makes CampaignEvents.HourlyTick throw on every campaign hour. Turn it off with: bew.crash_hourly_harmony off",
                  "Hourly Harmony crash test is OFF (patch removed).")
    End Function

    ''' <summary>
    ''' bew.crash_mission [once|every|off] — adds a mission logic that throws from its mission tick, like a broken mod
    ''' behaviour: once (default) on the next tick, or every tick until switched off or the mission ends.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("crash_mission", "bew")>
    Public Function CrashMissionCommand(args As List(Of String)) As String
        Dim current = Mission.Current
        If current Is Nothing Then Return "Start a battle or another mission first."
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim().ToLowerInvariant(), "once")
        Dim existing = current.GetMissionBehavior(Of CrashTestMissionLogic)()
        Select Case arg
            Case "off"
                If existing IsNot Nothing Then current.RemoveMissionBehavior(existing)
                Return "Mission crash test is OFF."
            Case "once", "every"
                If existing Is Nothing Then
                    existing = New CrashTestMissionLogic()
                    current.AddMissionBehavior(existing)
                End If
                existing.Arm(arg = "every")
                Return If(arg = "every",
                          "Mission crash test is ON: an exception is thrown on every mission tick. Turn it off with: bew.crash_mission off",
                          "Mission crash test: an exception will be thrown on the next mission tick.")
            Case Else
                Return "Usage: bew.crash_mission [once|every|off]"
        End Select
    End Function

    ''' <summary>1 when bew.crash_nre asked for a null reference on the next application tick.</summary>
    Private nreArmed As Integer
    ''' <summary>Read through a field so the compiler cannot see it is always Nothing.</summary>
    Private nullText As String = Nothing

    ''' <summary>
    ''' bew.crash_nre - an ordinary managed NullReferenceException on the next application tick. The CPU faults on the
    ''' null read first, so this checks that the native exception handler leaves managed faults alone (no hard crash
    ''' prompt) and the normal error window opens.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("crash_nre", "bew")>
    Public Function CrashNreCommand(args As List(Of String)) As String
        Threading.Interlocked.Exchange(nreArmed, 1)
        Return "A NullReferenceException will be thrown on the next application tick."
    End Function

    ''' <summary>Owner of the bew.crash_listener listener; ClearListeners removes it by this key.</summary>
    Private ReadOnly ListenerOwner As New Object()
    Private listenerEvent As String = ""
    ''' <summary>1 after the listener threw; it is removed on the next tick, not while the event is still running.</summary>
    Private listenerFired As Integer

    Private Sub ThrowFromListener()
        Threading.Interlocked.Exchange(listenerFired, 1)
        Throw New InvalidOperationException("BEW crash test: exception in a " & listenerEvent & " campaign listener")
    End Sub

    Private Sub ClearCrashListener()
        CampaignEvents.SettlementEntered.ClearListeners(ListenerOwner)
        CampaignEvents.MapEventEnded.ClearListeners(ListenerOwner)
        CampaignEvents.HeroKilledEvent.ClearListeners(ListenerOwner)
        listenerEvent = ""
    End Sub

    ''' <summary>
    ''' bew.crash_listener settlement|mapevent|herokilled|off - throws once from a listener of a campaign event that
    ''' changes the world (a party entering a settlement, a battle ending, a hero dying), the next time it fires. Tests
    ''' the impact, interrupted action and skipped listeners outside the hourly tick.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("crash_listener", "bew")>
    Public Function CrashListenerCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim().ToLowerInvariant(), "")
        ClearCrashListener()
        Select Case arg
            Case "off"
                Return "Listener crash test is OFF."
            Case "settlement"
                CampaignEvents.SettlementEntered.AddNonSerializedListener(ListenerOwner,
                    Sub(party As MobileParty, settlement As Settlement, hero As Hero) ThrowFromListener())
            Case "mapevent"
                CampaignEvents.MapEventEnded.AddNonSerializedListener(ListenerOwner,
                    Sub(mapEvent As MapEvent) ThrowFromListener())
            Case "herokilled"
                CampaignEvents.HeroKilledEvent.AddNonSerializedListener(ListenerOwner,
                    Sub(victim As Hero, killer As Hero, detail As KillCharacterAction.KillCharacterActionDetail, notify As Boolean) ThrowFromListener())
            Case Else
                Return "Usage: bew.crash_listener settlement|mapevent|herokilled|off   (throws once, the next time that event fires)"
        End Select
        listenerEvent = arg
        Return "Listener crash test is ON: the next " & arg & " event throws once."
    End Function

    ''' <summary>The garrison moved out by bew.corrupt_garrison and its settlement, for "off".</summary>
    Private corruptedGarrison As MobileParty = Nothing
    Private corruptedGarrisonHome As Settlement = Nothing

    ''' <summary>
    ''' bew.corrupt_garrison [settlement id|here|list|off] - moves a fief's garrison party out of its settlement while the fief
    ''' still points at it (integrity case P9, seen in a player's save). The next AI hourly tick of a lord that rates
    ''' the fief throws a NullReferenceException in SettlementHelper.IsGarrisonStarving. Without an id it takes the
    ''' first garrison; here takes the settlement you are in (or visited last); list prints all garrisons; off puts it
    ''' back.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("corrupt_garrison", "bew")>
    Public Function CorruptGarrisonCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim(), "")
        If arg.Equals("off", StringComparison.OrdinalIgnoreCase) Then
            If corruptedGarrison Is Nothing Then Return "No garrison was moved out."
            corruptedGarrison.CurrentSettlement = corruptedGarrisonHome
            Dim restored = corruptedGarrison.StringId & " is back in " & corruptedGarrisonHome.StringId & "."
            corruptedGarrison = Nothing
            corruptedGarrisonHome = Nothing
            Return restored
        End If
        If arg.Equals("list", StringComparison.OrdinalIgnoreCase) Then
            Dim lines = MobileParty.AllGarrisonParties.
                Where(Function(p) p.IsActive).
                Select(Function(p) PartyChecks.SettlementName(p.GarrisonPartyComponent?.Settlement) & ": " & p.StringId &
                    " (" & p.MemberRoster.TotalManCount & " men" & If(p.CurrentSettlement Is Nothing, ", OUTSIDE", "") & ")").
                OrderBy(Function(line) line).ToList()
            ExceptionContext.WriteLog(String.Join(Environment.NewLine, lines))
            Return lines.Count & " garrisons (settlement id, name: garrison party):" & Environment.NewLine & String.Join(Environment.NewLine, lines)
        End If
        If arg.Equals("here", StringComparison.OrdinalIgnoreCase) Then
            Dim here = If(MobileParty.MainParty.CurrentSettlement, MobileParty.MainParty.LastVisitedSettlement)
            If here Is Nothing Then Return "You are not in a settlement and have not visited one yet."
            arg = here.StringId
        End If
        If corruptedGarrison IsNot Nothing Then Return corruptedGarrison.StringId & " is already outside; use bew.corrupt_garrison off first."
        Dim party = MobileParty.AllGarrisonParties.FirstOrDefault(
            Function(p) p.IsActive AndAlso p.CurrentSettlement IsNot Nothing AndAlso
                (arg = "" OrElse p.CurrentSettlement.StringId.Equals(arg, StringComparison.OrdinalIgnoreCase)))
        If party Is Nothing Then Return "No garrison found" & If(arg = "", ".", " in " & arg & ".")
        corruptedGarrisonHome = party.CurrentSettlement
        corruptedGarrison = party
        party.CurrentSettlement = Nothing
        Return party.StringId & " moved out of " & corruptedGarrisonHome.StringId & " (P9). Run bew.integrity_check, or let time run to get the AI crash."
    End Function

    ''' <summary>The lord bew.corrupt_prisoner made a prisoner, and the state to give back.</summary>
    Private corruptedPrisoner As Hero = Nothing
    Private corruptedPrisonerState As Hero.CharacterStates

    ''' <summary>
    ''' bew.corrupt_prisoner [off] - puts a lord who is waiting in a settlement into the prisoner state without any
    ''' party or settlement holding them, like a TakePrisonerAction cut off half-way (integrity case H6). off gives
    ''' the old state back.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("corrupt_prisoner", "bew")>
    Public Function CorruptPrisonerCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim(), "")
        If arg.Equals("off", StringComparison.OrdinalIgnoreCase) Then
            If corruptedPrisoner Is Nothing Then Return "No lord was made a prisoner."
            corruptedPrisoner.ChangeState(corruptedPrisonerState)
            Dim restored = corruptedPrisoner.StringId & " is " & corruptedPrisonerState.ToString() & " again."
            corruptedPrisoner = Nothing
            Return restored
        End If
        If corruptedPrisoner IsNot Nothing Then Return corruptedPrisoner.StringId & " is already a broken prisoner; use bew.corrupt_prisoner off first."
        Dim lord = Hero.AllAliveHeroes.FirstOrDefault(
            Function(h) h.IsLord AndAlso Not h.IsChild AndAlso h.HeroState = Hero.CharacterStates.Active AndAlso
                h.Clan IsNot Clan.PlayerClan AndAlso h.PartyBelongedTo Is Nothing AndAlso h.StayingInSettlement IsNot Nothing AndAlso
                h.GovernorOf Is Nothing)
        If lord Is Nothing Then Return "No lord is waiting in a settlement right now; try again later."
        corruptedPrisoner = lord
        corruptedPrisonerState = lord.HeroState
        lord.ChangeState(Hero.CharacterStates.Prisoner)
        Return lord.StringId & " (" & lord.Name?.ToString() & ") is now a prisoner nobody holds (H6). Run bew.integrity_check; bew.corrupt_prisoner off undoes it."
    End Function

    ''' <summary>Called from the BEW submodule's OnApplicationTick, inside the game's tick.</summary>
    Public Sub TickCrashTests()
        If listenerFired <> 0 AndAlso Threading.Interlocked.Exchange(listenerFired, 0) <> 0 Then
            Try
                ClearCrashListener()
            Catch
            End Try
        End If
        If nreArmed = 0 OrElse Threading.Interlocked.Exchange(nreArmed, 0) = 0 Then Return
        Dim length = nullText.Length
        Console.WriteLine("BetterExceptionWindow: crash_nre did not throw (" & length & ")")
    End Sub
End Module

''' <summary>The mission logic added by bew.crash_mission.</summary>
Public Class CrashTestMissionLogic
    Inherits MissionLogic

    Private every As Boolean
    Private armed As Boolean

    Public Sub Arm(everyTick As Boolean)
        every = everyTick
        armed = True
    End Sub

    Public Overrides Sub OnMissionTick(dt As Single)
        If Not armed Then Exit Sub
        If Not every Then armed = False
        Throw New InvalidOperationException("BEW crash test: exception in a mission behaviour tick")
    End Sub
End Class
