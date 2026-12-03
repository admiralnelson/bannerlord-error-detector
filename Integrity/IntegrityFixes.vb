Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.CampaignSystem.Settlements
Imports TaleWorlds.Library
Imports TaleWorlds.Localization

''' <summary>A repair the player can apply to one finding from the error window (or bew.fix_garrison).</summary>
Public NotInheritable Class IntegrityFix
    Public RuleId As String
    ''' <summary>The finding's object, e.g. "garrison_party_x (garrison of y)".</summary>
    Public Subject As String
    ''' <summary>Link text, e.g. "Put it back into Berkhamsted Castle" (localized).</summary>
    Public Label As String
    ''' <summary>"" when it can be applied now, else why not (localized).</summary>
    Public Check As Func(Of String)
    ''' <summary>Applies it and returns what was done (localized). Throws when it fails.</summary>
    Public Apply As Func(Of String)
End Class

''' <summary>A repair that was applied in this campaign, for the window, the reports and the save metadata.</summary>
Public NotInheritable Class IntegrityFixRecord
    Public Time As DateTime
    Public RuleId As String
    Public Subject As String
    Public Result As String

    Public Overrides Function ToString() As String
        Return Time.ToString("HH:mm:ss") & " " & RuleId & " " & Subject & ": " & Result
    End Function
End Class

''' <summary>
''' Safe repairs for integrity findings, one rule at a time. A repair is only offered when its mechanism was checked in
''' the game code and it does what the game itself does, with no campaign events fired (the error window can be open
''' in the middle of a broken tick, and events run every mod's listeners). It never deletes what can be put back.
''' </summary>
Public Module IntegrityFixes
    Private appliedCampaign As WeakReference = Nothing
    Private ReadOnly appliedList As New List(Of IntegrityFixRecord)

    ''' <summary>The repairs applied in the current campaign, oldest first.</summary>
    Public ReadOnly Property Applied As List(Of IntegrityFixRecord)
        Get
            Dim current = Campaign.Current
            If current Is Nothing OrElse appliedCampaign Is Nothing OrElse appliedCampaign.Target IsNot current Then Return New List(Of IntegrityFixRecord)
            Return appliedList
        End Get
    End Property

    ''' <summary>The repair for this finding, or Nothing when its rule has none.</summary>
    Public Function Find(finding As IntegrityFinding) As IntegrityFix
        If finding Is Nothing Then Return Nothing
        Dim party = TryCast(finding.Target, MobileParty)
        Select Case finding.RuleId
            Case "P9"
                If party IsNot Nothing Then Return GarrisonFix(party, finding.Subject)
            Case "P2"
                ' The finding's target is the army's leader party (to match it against the breadcrumbs).
                Dim stuck = Kingdom.All.Where(Function(k) k IsNot Nothing).SelectMany(Function(k) k.Armies).
                    FirstOrDefault(Function(a) a IsNot Nothing AndAlso a.LeaderParty Is party AndAlso a.IsDispersing)
                If stuck IsNot Nothing Then Return DispersingFix(stuck, finding.Subject)
            Case "P3"
                ' Only the party side ("follows an army that does not list it"); an army without a leader has no fix.
                If party IsNot Nothing AndAlso party.Army IsNot Nothing Then Return ArmyLinkFix(party, finding.Subject)
        End Select
        Return Nothing
    End Function

    Private ReadOnly ArmyIsDispersingField As Reflection.FieldInfo = HarmonyLib.AccessTools.Field(GetType(Army), "_armyIsDispersing")
    Private ReadOnly PartyArmyField As Reflection.FieldInfo = HarmonyLib.AccessTools.Field(GetType(MobileParty), "_army")

    ''' <summary>
    ''' P2: clears Army._armyIsDispersing, the last thing Army.DisperseInternal does. A disperse that was cut off left
    ''' it set, and every later disperse returns at once; once cleared, the game can disband the army the normal way
    ''' (objective finished, leader gone, not enough parties). Only while the leader is still in its own army, so the
    ''' army is whole enough to go on. A battle does not matter: only the flag changes.
    ''' </summary>
    Private Function DispersingFix(army As Army, subject As String) As IntegrityFix
        If ArmyIsDispersingField Is Nothing Then Return Nothing
        Dim t = Function(text As String) New TextObject(text).ToString()
        Dim leader = army.LeaderParty
        Return New IntegrityFix With {
            .RuleId = "P2",
            .Subject = subject,
            .Label = t("{=BewFixP2}Clear the stuck flag so the army can disband normally"),
            .Check = Function()
                         If Campaign.Current Is Nothing OrElse Not ExceptionContext.IsMainThread Then Return t("{=BewFixReasonThread}the game is not running on this thread")
                         If Not army.IsDispersing Then Return t("{=BewFixReasonAlreadyFixed}it is already fixed")
                         If leader Is Nothing OrElse Not leader.IsActive OrElse leader.Army IsNot army OrElse Not army.Parties.Contains(leader) Then Return t("{=BewFixReasonArmyLeader}the army's leader has left it")
                         ' No battle condition: clearing the flag touches no party, link or map event, and an army that
                         ' disperses at the end of its battle is the usual way P2 starts (a listener of
                         ' OnPartyRemovedFromArmy / OnPartyLeftArmy throws inside DisperseInternal).
                         Return ""
                     End Function,
            .Apply = Function()
                         ArmyIsDispersingField.SetValue(army, False)
                         Return New TextObject("{=BewFixP2Done}the army of {PARTY} can disband again").SetTextVariable("PARTY", leader.StringId).ToString()
                     End Function}
    End Function

    ''' <summary>
    ''' P3: a party points at an army that does not list it. Takes it out the way Army.OnRemovePartyInternal ends:
    ''' MobileParty._army cleared (the Army setter would call OnRemovePartyInternal on an army that does not have it and
    ''' fire OnPartyRemovedFromArmy / OnPartyLeftArmy), detached from the army leader, AI initiative reset and a rethink
    ''' at the next hourly tick, so the lord goes on alone. Not for the army's leader, nor in a battle or a siege camp
    ''' (detaching there changes the map event and the siege).
    ''' </summary>
    Private Function ArmyLinkFix(party As MobileParty, subject As String) As IntegrityFix
        If PartyArmyField Is Nothing Then Return Nothing
        Dim t = Function(text As String) New TextObject(text).ToString()
        Dim army = party.Army
        Return New IntegrityFix With {
            .RuleId = "P3",
            .Subject = subject,
            .Label = t("{=BewFixP3}Take it out of the army; it goes on alone"),
            .Check = Function()
                         If Campaign.Current Is Nothing OrElse Not ExceptionContext.IsMainThread Then Return t("{=BewFixReasonThread}the game is not running on this thread")
                         If party.Army IsNot army OrElse army.Parties.Contains(party) Then Return t("{=BewFixReasonAlreadyFixed}it is already fixed")
                         If Not party.IsActive Then Return t("{=BewFixReasonGone}the party no longer exists")
                         If party Is MobileParty.MainParty Then Return t("{=BewFixReasonPlayer}it is your own party")
                         If army.LeaderParty Is party Then Return t("{=BewFixReasonLeader}it leads the army")
                         If party.MapEvent IsNot Nothing Then Return t("{=BewFixReasonBattle}a battle is going on")
                         If party.BesiegerCamp IsNot Nothing Then Return t("{=BewFixReasonSiegeCamp}it is in a siege camp")
                         Return ""
                     End Function,
            .Apply = Function()
                         PartyArmyField.SetValue(party, Nothing)
                         If party.AttachedTo IsNot Nothing AndAlso party.AttachedTo Is army.LeaderParty Then party.AttachedTo = Nothing
                         party.Ai.SetInitiative(1.0F, 1.0F, 24.0F)
                         party.Ai.RethinkAtNextHourlyTick = True
                         party.Party.SetVisualAsDirty()
                         If party.Army IsNot Nothing Then Throw New InvalidOperationException("the party still points at an army")
                         Return New TextObject("{=BewFixP3Done}{PARTY} left the army of {LEADER} and goes on alone").
                             SetTextVariable("PARTY", party.StringId).SetTextVariable("LEADER", If(army.LeaderParty?.StringId, "?")).ToString()
                     End Function}
    End Function

    ''' <summary>Checks, applies and records a repair. Returns what was done, or "" with the reason in <paramref name="failure"/>.</summary>
    Public Function Run(fix As IntegrityFix, ByRef failure As String) As String
        failure = ""
        Try
            Dim reason = fix.Check()
            If reason <> "" Then
                failure = reason
                Return ""
            End If
            Dim result = fix.Apply()
            Dim current = Campaign.Current
            If appliedCampaign Is Nothing OrElse appliedCampaign.Target IsNot current Then
                appliedCampaign = New WeakReference(current)
                appliedList.Clear()
            End If
            Dim record As New IntegrityFixRecord With {.Time = DateTime.Now, .RuleId = fix.RuleId, .Subject = fix.Subject, .Result = result}
            appliedList.Add(record)
            ExceptionContext.WriteLog("BEW integrity: fixed by the player: " & record.ToString())
            Return result
        Catch ex As Exception
            failure = New TextObject("{=BewFixFailed}The fix failed: {ERROR}").SetTextVariable("ERROR", ex.GetType().Name & ": " & ex.Message).ToString()
            ExceptionContext.WriteLog("BEW integrity: fix " & fix.RuleId & " " & fix.Subject & " failed: " & ex.ToString())
            Return ""
        End Try
    End Function

    ''' <summary>"P9 garrison_party_x; ..." for the save metadata (BEW.Fixed), "" when nothing was repaired.</summary>
    Public Function Describe() As String
        Return String.Join("; ", Applied.Select(Function(r) r.RuleId & " " & r.Subject))
    End Function

    ''' <summary>Metadata entry written into saves of a campaign that BEW repaired. Value: <see cref="Describe"/>.</summary>
    Public Const MetaDataKey As String = "BEW.Fixed"

    ''' <summary>
    ''' P9: puts the garrison back into its settlement with MobileParty.CurrentSettlement, as
    ''' GarrisonPartyComponent.InitializationArgs does when the game creates a garrison (the setter adds the party to the
    ''' settlement's parties and moves it to the gate; no event). EnterSettlementAction is not used: it fires
    ''' OnSettlementEntered for every mod. Only when the fief still points at this party (Town.GarrisonPartyComponent),
    ''' so the settlement does not end up with two garrisons, and not during a battle or a siege.
    ''' </summary>
    Private Function GarrisonFix(party As MobileParty, subject As String) As IntegrityFix
        Dim home = party.GarrisonPartyComponent?.Settlement
        If home Is Nothing OrElse home.Town Is Nothing Then Return Nothing
        Dim t = Function(text As String) New TextObject(text).ToString()
        Return New IntegrityFix With {
            .RuleId = "P9",
            .Subject = subject,
            .Label = New TextObject("{=BewFixP9}Put it back into {SETTLEMENT}").SetTextVariable("SETTLEMENT", home.Name).ToString(),
            .Check = Function()
                         If Campaign.Current Is Nothing OrElse Not ExceptionContext.IsMainThread Then Return t("{=BewFixReasonThread}the game is not running on this thread")
                         If Not party.IsActive Then Return t("{=BewFixReasonGone}the party no longer exists")
                         If party.CurrentSettlement Is home Then Return t("{=BewFixReasonDone}it is already back")
                         If party.MapEvent IsNot Nothing OrElse home.Party.MapEvent IsNot Nothing Then Return t("{=BewFixReasonBattle}a battle is going on")
                         If home.Party.SiegeEvent IsNot Nothing OrElse home.SiegeEvent IsNot Nothing Then Return t("{=BewFixReasonSiege}the settlement is under siege")
                         If home.Town.GarrisonParty IsNot party Then Return t("{=BewFixReasonOtherGarrison}the settlement has another garrison")
                         Return ""
                     End Function,
            .Apply = Function()
                         party.CurrentSettlement = home
                         If party.CurrentSettlement IsNot home Then Throw New InvalidOperationException("the party did not enter " & home.StringId)
                         Return New TextObject("{=BewFixP9Done}{PARTY} is back in {SETTLEMENT}").
                             SetTextVariable("PARTY", party.StringId).SetTextVariable("SETTLEMENT", home.Name).ToString()
                     End Function}
    End Function

    ''' <summary>
    ''' bew.fix_garrison [party id|all] - applies the P9 repair: puts garrisons that are outside their settlement back
    ''' in. Without an argument it lists them.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("fix_garrison", "bew")>
    Public Function FixGarrisonCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim(), "")
        Dim results = IntegrityCheck.RunAll()
        If results Is Nothing Then Return "The integrity check runs on the game thread only."
        Dim fixes = results.SelectMany(Function(r) r.Findings).Where(Function(f) f.RuleId = "P9").
            Select(Function(f) Find(f)).Where(Function(f) f IsNot Nothing).ToList()
        If fixes.Count = 0 Then Return "No garrison outside its settlement (P9)."
        If arg = "" Then
            Return fixes.Count & " garrison(s) outside their settlement; run bew.fix_garrison <party id> or bew.fix_garrison all:" & Environment.NewLine &
                String.Join(Environment.NewLine, fixes.Select(Function(f) "  " & f.Subject & If(f.Check() = "", "", " (cannot fix now: " & f.Check() & ")")))
        End If
        Dim lines As New List(Of String)
        For Each item In fixes.Where(Function(f) arg.Equals("all", StringComparison.OrdinalIgnoreCase) OrElse f.Subject.StartsWith(arg & " ", StringComparison.OrdinalIgnoreCase))
            Dim failure = ""
            Dim result = Run(item, failure)
            lines.Add(If(result <> "", result, item.Subject & ": " & failure))
        Next
        If lines.Count = 0 Then Return "No garrison " & arg & " outside its settlement."
        Return String.Join(Environment.NewLine, lines)
    End Function

    ''' <summary>
    ''' bew.integrity_fix [number|all] - runs the integrity check and lists every finding BEW can repair (P2, P3, P9);
    ''' with a number from that list, or all, applies the repair.
    ''' </summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("integrity_fix", "bew")>
    Public Function IntegrityFixCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim(), "")
        Dim results = IntegrityCheck.RunAll()
        If results Is Nothing Then Return "The integrity check runs on the game thread only."
        Dim fixes = IntegrityCheck.SortedFindings(results).Select(Function(f) Find(f)).Where(Function(f) f IsNot Nothing).ToList()
        If fixes.Count = 0 Then Return "Nothing to repair: no finding with a fix (P2, P3, P9)."
        Dim number As Integer
        If arg = "" OrElse (Not arg.Equals("all", StringComparison.OrdinalIgnoreCase) AndAlso Not Integer.TryParse(arg, number)) Then
            Return fixes.Count & " finding(s) can be repaired; run bew.integrity_fix <number> or bew.integrity_fix all:" & Environment.NewLine &
                String.Join(Environment.NewLine, fixes.Select(Function(f, i) "  " & (i + 1) & ". " & f.RuleId & " " & f.Subject & ": " & f.Label &
                    If(f.Check() = "", "", " (cannot be fixed now: " & f.Check() & ")")))
        End If
        Dim chosen = If(arg.Equals("all", StringComparison.OrdinalIgnoreCase), fixes,
                        fixes.Where(Function(f, i) i + 1 = number).ToList())
        If chosen.Count = 0 Then Return "No repair number " & arg & "; run bew.integrity_fix to see the list."
        Dim lines As New List(Of String)
        For Each item In chosen
            Dim failure = ""
            Dim result = Run(item, failure)
            lines.Add(item.RuleId & " " & If(result <> "", result, item.Subject & ": " & failure))
        Next
        Return String.Join(Environment.NewLine, lines)
    End Function
End Module
