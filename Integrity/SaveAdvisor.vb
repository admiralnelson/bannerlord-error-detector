Imports Newtonsoft.Json
Imports Newtonsoft.Json.Converters
Imports TaleWorlds.Localization

''' <summary>The emergency save verdict, from safest to worst.</summary>
Public Enum SaveVerdict
    Safe = 0
    Careful = 1
    Risky = 2
    DoNotSave = 3
End Enum

''' <summary>The verdict and the reasons that led to it, shown next to the emergency save button.</summary>
Public NotInheritable Class SaveAdvice
    <JsonConverter(GetType(StringEnumConverter))>
    Public Verdict As SaveVerdict = SaveVerdict.Safe
    ''' <summary>One line per factor that raised the verdict (localized).</summary>
    Public ReadOnly Reasons As New List(Of String)

    Friend Sub Raise(verdict As SaveVerdict, reason As String)
        If verdict > Me.Verdict Then Me.Verdict = verdict
        Reasons.Add(reason)
    End Sub
End Class

''' <summary>
''' WP3 Emergency Save Advisor: rates how safe it is to save now, before the player presses the button. Factors
''' (rencana kerja F1-F8): F2 impact, F3 game state, F4 repeats, F5 integrity findings, F6 save definition errors,
''' F8 native memory errors. F1 (empty behavior store) is always handled by the emergency save itself, and F7 (name
''' taken) by its refusal to overwrite, so neither changes the verdict.
''' </summary>
Public Module SaveAdvisor
    Public Function Evaluate(context As ExceptionContext, ex As Exception, occurrenceCount As Integer) As SaveAdvice
        Dim advice As New SaveAdvice()
        If context Is Nothing Then Return advice
        Dim t = Function(text As String) New TextObject(text).ToString()

        ' F2 / F3: what the game was doing.
        Select Case context.Impact
            Case ImpactKind.DuringSave
                advice.Raise(SaveVerdict.DoNotSave, t("{=BewAdviceDuringSave}The error happened while saving: saving again will most likely fail the same way."))
            Case ImpactKind.DuringLoad
                advice.Raise(SaveVerdict.DoNotSave, t("{=BewAdviceDuringLoad}The error happened while loading: the campaign is only partly set up."))
            Case ImpactKind.WorldChange
                advice.Raise(SaveVerdict.Careful, t("{=BewAdviceWorldChange}A campaign action or event was cut off, so part of the world may be half-changed."))
            Case ImpactKind.Mission
                advice.Raise(SaveVerdict.Careful, t("{=BewAdviceMission}The error happened in a battle or mission."))
            Case ImpactKind.Unknown
                advice.Raise(SaveVerdict.Careful, t("{=BewAdviceUnknown}BEW could not tell what the error interrupted."))
        End Select
        If context.IsSaving AndAlso context.Impact <> ImpactKind.DuringSave Then
            advice.Raise(SaveVerdict.DoNotSave, t("{=BewAdviceStillSaving}The game was in the middle of saving."))
        End If
        If context.InPlayerEncounter Then
            advice.Raise(SaveVerdict.Careful, t("{=BewAdviceEncounter}You are in an encounter: its half-finished state is saved too."))
        End If

        ' F4: every repeat of a world-changing error applies part of the game logic again.
        If occurrenceCount > 1 AndAlso context.Impact = ImpactKind.WorldChange Then
            advice.Raise(SaveVerdict.Risky, New TextObject("{=BewAdviceRepeated}This error has happened {COUNT} times; each repeat may have applied part of the game logic again.").SetTextVariable("COUNT", occurrenceCount).ToString())
        End If
        If SessionTaint.IsTainted Then
            advice.Raise(SaveVerdict.Careful, t("{=BewAdviceTainted}Earlier errors in this session were continued past."))
        End If
        Dim fixed = IntegrityFixes.Applied.Count
        If fixed > 0 Then
            advice.Raise(SaveVerdict.Careful, New TextObject("{=BewAdviceFixed}You repaired {COUNT} broken states with BEW: save to a new slot, keep your old save, and load the new one once to check it.").SetTextVariable("COUNT", fixed).ToString())
        End If

        ' F5 / F6: the world integrity check.
        Dim results = context.IntegrityResults
        If results Is Nothing Then
            If context.HasCampaign Then advice.Raise(SaveVerdict.Careful, t("{=BewAdviceNoCheck}The world integrity check did not run."))
        Else
            Dim findings = results.SelectMany(Function(r) r.Findings).ToList()
            If findings.Any(Function(f) f.RuleId = "D6") Then
                advice.Raise(SaveVerdict.DoNotSave, t("{=BewAdviceDefinitions}The save definitions have errors: the game refuses every save."))
            End If
            Dim red = findings.Where(Function(f) f.Severity = IntegritySeverity.Red AndAlso f.RuleId <> "D6").ToList()
            Dim orange = findings.Where(Function(f) f.Severity = IntegritySeverity.Orange).ToList()
            If red.Count > 0 Then
                advice.Raise(SaveVerdict.Risky, New TextObject("{=BewAdviceRedFindings}The world integrity check found {COUNT} possible broken states that make the game throw; saving keeps them.").SetTextVariable("COUNT", red.Count).ToString())
            End If
            If orange.Count > 0 Then
                advice.Raise(If(orange.Any(Function(f) f.Involved), SaveVerdict.Risky, SaveVerdict.Careful),
                             New TextObject("{=BewAdviceOrangeFindings}The world integrity check found {COUNT} possible broken links that saving keeps.").SetTextVariable("COUNT", orange.Count).ToString())
            End If
        End If

        ' F8: the engine read or wrote invalid memory.
        If ex IsNot Nothing AndAlso ExceptionRouter.IsCorruptedState(ex) Then
            advice.Raise(SaveVerdict.Risky, t("{=BewAdviceMemory}The game engine read or wrote invalid memory; data in memory may already be damaged."))
        End If
        Return advice
    End Function

    Public Function VerdictText(verdict As SaveVerdict) As String
        Select Case verdict
            Case SaveVerdict.Safe : Return New TextObject("{=BewVerdictSafe}Safe").ToString()
            Case SaveVerdict.Careful : Return New TextObject("{=BewVerdictCareful}Careful").ToString()
            Case SaveVerdict.Risky : Return New TextObject("{=BewVerdictRisky}Risky").ToString()
            Case Else : Return New TextObject("{=BewVerdictDoNotSave}Do not save").ToString()
        End Select
    End Function

    Public Function SuggestionText(verdict As SaveVerdict) As String
        Select Case verdict
            Case SaveVerdict.Safe
                Return New TextObject("{=BewSuggestSafe}The world looks fine. Still save to a new slot and keep your last normal save.").ToString()
            Case SaveVerdict.Careful
                Return New TextObject("{=BewSuggestCareful}Save to a new slot, keep your old saves, and load the new save once to check that it works.").ToString()
            Case SaveVerdict.Risky
                Return New TextObject("{=BewSuggestRisky}The world is probably damaged. Save only to a new slot, and prefer going back to your last normal save.").ToString()
            Case Else
                Return New TextObject("{=BewSuggestDoNotSave}Saving now will most likely fail or write a broken save. You can still save a forensic copy for a bug report; do not keep playing from it.").ToString()
        End Select
    End Function

    Public Function VerdictColor(verdict As SaveVerdict) As String
        Select Case verdict
            Case SaveVerdict.Safe : Return "#3a9a3a"
            Case SaveVerdict.Careful : Return "#c9a800"
            Case SaveVerdict.Risky : Return "#d06000"
            Case Else : Return "darkred"
        End Select
    End Function

    ''' <summary>Background of the emergency save box for the verdict: green, light yellow, yellow or red.</summary>
    Public Function VerdictBackground(verdict As SaveVerdict) As String
        Select Case verdict
            Case SaveVerdict.Safe : Return "#dff5d8"
            Case SaveVerdict.Careful : Return "lightgoldenrodyellow"
            Case SaveVerdict.Risky : Return "#ffe38a"
            Case Else : Return "#f8d7d7"
        End Select
    End Function
End Module
