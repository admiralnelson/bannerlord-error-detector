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
        Select Case finding.RuleId
            Case "P9"
                Dim party = TryCast(finding.Target, MobileParty)
                If party IsNot Nothing Then Return GarrisonFix(party, finding.Subject)
        End Select
        Return Nothing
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
End Module
