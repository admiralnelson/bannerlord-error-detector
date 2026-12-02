Imports System.IO
Imports System.Text
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Converters
Imports Newtonsoft.Json.Linq
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.Library

''' <summary>How bad a finding is. Red: the game will throw or break; orange: likely broken; yellow: suspicious.</summary>
Public Enum IntegritySeverity
    Info = 0
    Yellow = 1
    Orange = 2
    Red = 3
End Enum

''' <summary>One broken invariant on one object.</summary>
Public NotInheritable Class IntegrityFinding
    ''' <summary>Case id from rules.json, e.g. "P9".</summary>
    Public RuleId As String
    <JsonConverter(GetType(StringEnumConverter))>
    Public Severity As IntegritySeverity
    Public Title As String
    ''' <summary>The object, e.g. "garrison_party_1 (Worcester Castle)".</summary>
    Public Subject As String
    Public Detail As String

    Public Overrides Function ToString() As String
        Return "[" & Severity.ToString().ToLowerInvariant() & "] " & RuleId & " " & Title & ": " & Subject &
            If(String.IsNullOrEmpty(Detail), "", " - " & Detail)
    End Function
End Class

''' <summary>What one check produced: its findings, its cost, and its own failure if it threw.</summary>
Public NotInheritable Class IntegrityCheckResult
    Public Name As String
    Public ReadOnly Findings As New List(Of IntegrityFinding)
    ''' <summary>Findings past the per-rule cap, counted but not stored.</summary>
    Public Dropped As Integer
    Public Milliseconds As Double
    ''' <summary>Set when the check threw or could not run (field not found, time budget used up).</summary>
    Public Failure As String = ""
End Class

''' <summary>Passed to a check; it adds findings by rule id and the runner fills severity and title from rules.json.</summary>
Public NotInheritable Class IntegritySink
    Private Const MaxPerRule As Integer = 50
    Private ReadOnly result As IntegrityCheckResult
    Private ReadOnly perRule As New Dictionary(Of String, Integer)

    Friend Sub New(result As IntegrityCheckResult)
        Me.result = result
    End Sub

    Public Sub Add(ruleId As String, subject As String, Optional detail As String = "")
        Dim count As Integer
        perRule.TryGetValue(ruleId, count)
        perRule(ruleId) = count + 1
        If count >= MaxPerRule Then
            result.Dropped += 1
            Exit Sub
        End If
        Dim rule = IntegrityRules.Find(ruleId)
        result.Findings.Add(New IntegrityFinding With {
            .RuleId = ruleId, .Severity = rule.Severity, .Title = rule.Title, .Subject = subject, .Detail = detail})
    End Sub
End Class

''' <summary>A case from rules.json.</summary>
Public NotInheritable Class IntegrityRule
    Public Id As String
    Public Severity As IntegritySeverity
    Public Title As String
    ''' <summary>Where the case is described, e.g. "campaign-state-corruption.md#P9".</summary>
    Public Doc As String = ""
End Class

''' <summary>
''' The rule catalogue (BetterExceptionWindow/rules.json): id, severity, title and doc link per case. Kept out of the
''' code so severities can be tuned and the same file can be read by the offline save inspector.
''' </summary>
Public Module IntegrityRules
    Private rules As Dictionary(Of String, IntegrityRule) = Nothing
    Private ReadOnly gate As New Object()

    Public ReadOnly RulesPath As String = BewBasePath() & "\rules.json"

    ''' <summary>The rule for this id; an unknown id becomes an orange rule titled with the id, never an error.</summary>
    Public Function Find(id As String) As IntegrityRule
        Dim rule As IntegrityRule = Nothing
        If Load().TryGetValue(id, rule) Then Return rule
        Return New IntegrityRule With {.Id = id, .Severity = IntegritySeverity.Orange, .Title = id}
    End Function

    Private Function Load() As Dictionary(Of String, IntegrityRule)
        SyncLock gate
            If rules IsNot Nothing Then Return rules
            rules = New Dictionary(Of String, IntegrityRule)(StringComparer.OrdinalIgnoreCase)
            Try
                For Each item As JObject In JArray.Parse(File.ReadAllText(RulesPath))
                    Dim id = CStr(item("id"))
                    If String.IsNullOrEmpty(id) Then Continue For
                    Dim severity As IntegritySeverity
                    If Not [Enum].TryParse(CStr(item("severity")), True, severity) Then severity = IntegritySeverity.Orange
                    rules(id) = New IntegrityRule With {
                        .Id = id, .Severity = severity,
                        .Title = If(CStr(item("title")), id), .Doc = If(CStr(item("doc")), "")}
                Next
            Catch ex As Exception
                ExceptionContext.WriteLog("BEW integrity: could not read " & RulesPath & ": " & ex.Message)
            End Try
            Return rules
        End SyncLock
    End Function
End Module

''' <summary>
''' World integrity check runner (WP4a). Runs every registered check on the game thread, each in its own try/catch and
''' timed, and stops starting new checks once the time budget is used up. Checks only read game state.
''' </summary>
Public Module IntegrityCheck
    Private NotInheritable Class CheckEntry
        Public Name As String
        Public Run As Action(Of IntegritySink)
    End Class

    Private ReadOnly checks As New List(Of CheckEntry) From {
        New CheckEntry With {.Name = "garrisons", .Run = AddressOf PartyChecks.CheckGarrisons}
    }

    ''' <summary>Runs all checks. Returns Nothing when there is no campaign or this is not the game thread.</summary>
    Public Function RunAll(Optional budgetMs As Double = 2000) As List(Of IntegrityCheckResult)
        If Campaign.Current Is Nothing OrElse Not ExceptionContext.IsMainThread Then Return Nothing
        Dim results As New List(Of IntegrityCheckResult)
        Dim total = Stopwatch.StartNew()
        For Each check In checks
            Dim result As New IntegrityCheckResult With {.Name = check.Name}
            results.Add(result)
            If total.Elapsed.TotalMilliseconds > budgetMs Then
                result.Failure = "skipped: time budget used up"
                Continue For
            End If
            Dim watch = Stopwatch.StartNew()
            Try
                check.Run(New IntegritySink(result))
            Catch ex As Exception
                result.Failure = ex.GetType().Name & ": " & ex.Message
            End Try
            result.Milliseconds = watch.Elapsed.TotalMilliseconds
        Next
        Return results
    End Function

    ''' <summary>Plain-text report, worst findings first.</summary>
    Public Function Describe(results As List(Of IntegrityCheckResult)) As String
        Dim findings = results.SelectMany(Function(r) r.Findings).OrderByDescending(Function(f) f.Severity).ToList()
        Dim dropped = results.Sum(Function(r) r.Dropped)
        Dim text As New StringBuilder()
        text.Append("BEW integrity check: ").Append(results.Count).Append(" check(s), ").
            Append(results.Sum(Function(r) r.Milliseconds).ToString("0.0")).Append(" ms, ").
            Append(findings.Count + dropped).Append(" finding(s)").AppendLine()
        For Each finding In findings
            text.Append("  ").Append(finding.ToString()).AppendLine()
        Next
        If dropped > 0 Then text.Append("  ... ").Append(dropped).Append(" more not listed").AppendLine()
        For Each result In results.Where(Function(r) r.Failure <> "")
            text.Append("  check ").Append(result.Name).Append(" did not finish: ").Append(result.Failure).AppendLine()
        Next
        Return text.ToString().TrimEnd()
    End Function

    ''' <summary>bew.integrity_check: runs the world integrity checks now and prints the findings (also to the log).</summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("integrity_check", "bew")>
    Public Function IntegrityCheckCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim results = RunAll()
        If results Is Nothing Then Return "The integrity check runs on the game thread only."
        Dim report = Describe(results)
        ExceptionContext.WriteLog(report)
        Return report
    End Function
End Module
