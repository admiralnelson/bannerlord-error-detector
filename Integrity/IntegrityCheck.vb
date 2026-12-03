Imports System.IO
Imports System.Text
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Converters
Imports Newtonsoft.Json.Linq
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.Library
Imports TaleWorlds.Localization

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
    ''' <summary>
    ''' The object was an argument of one of the last campaign events or actions (breadcrumbs): most likely left
    ''' broken by the action this error interrupted, not by an older problem in the save (WP4 T1).
    ''' </summary>
    Public Involved As Boolean
    ''' <summary>The game object, to match it against the breadcrumbs. Not written to the report.</summary>
    <JsonIgnore>
    Public Target As Object

    Public Overrides Function ToString() As String
        Return "[" & Severity.ToString().ToLowerInvariant() & "] " & RuleId & " " & Title & ": " & Subject &
            If(String.IsNullOrEmpty(Detail), "", " - " & Detail) & If(Involved, " (in the last campaign events)", "")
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

    Public Sub Add(ruleId As String, subject As String, Optional detail As String = "", Optional target As Object = Nothing)
        Dim count As Integer
        perRule.TryGetValue(ruleId, count)
        perRule(ruleId) = count + 1
        If count >= MaxPerRule Then
            result.Dropped += 1
            Exit Sub
        End If
        Dim rule = IntegrityRules.Find(ruleId)
        result.Findings.Add(New IntegrityFinding With {
            .RuleId = ruleId, .Severity = rule.Severity, .Title = LocalizedTitle(rule), .Subject = subject, .Detail = detail, .Target = target})
    End Sub

    ''' <summary>The title from the language files (string id BewRule + case id), or the English one from rules.json.</summary>
    Private Shared Function LocalizedTitle(rule As IntegrityRule) As String
        Try
            Return New TextObject("{=BewRule" & rule.Id & "}" & rule.Title).ToString()
        Catch
            Return rule.Title
        End Try
    End Function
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
        ''' <summary>T0: reads only modules and definitions, so it is safe while a campaign is still loading.</summary>
        Public Environment As Boolean
    End Class

    Private ReadOnly checks As New List(Of CheckEntry) From {
        New CheckEntry With {.Name = "environment", .Run = AddressOf EnvironmentChecks.CheckEnvironment, .Environment = True},
        New CheckEntry With {.Name = "garrisons", .Run = AddressOf PartyChecks.CheckGarrisons},
        New CheckEntry With {.Name = "heroes", .Run = AddressOf WorldChecks.CheckHeroes},
        New CheckEntry With {.Name = "parties", .Run = AddressOf WorldChecks.CheckParties},
        New CheckEntry With {.Name = "armies", .Run = AddressOf WorldChecks.CheckArmies},
        New CheckEntry With {.Name = "factions", .Run = AddressOf WorldChecks.CheckFactions},
        New CheckEntry With {.Name = "sieges", .Run = AddressOf WorldChecks.CheckSieges},
        New CheckEntry With {.Name = "bandits", .Run = AddressOf WorldChecks.CheckBandits},
        New CheckEntry With {.Name = "banners", .Run = AddressOf NativeRiskChecks.CheckBanners},
        New CheckEntry With {.Name = "rosters", .Run = AddressOf NativeRiskChecks.CheckRosters},
        New CheckEntry With {.Name = "hero templates", .Run = AddressOf NativeRiskChecks.CheckHeroTemplates},
        New CheckEntry With {.Name = "positions", .Run = AddressOf NativeRiskChecks.CheckPositions}
    }

    ''' <summary>
    ''' Sets <see cref="IntegrityFinding.Involved"/> for findings on objects from the last breadcrumbs. A breadcrumb
    ''' argument can be the PartyBase of a mobile party or settlement, so both sides are matched.
    ''' </summary>
    Private Sub MarkInvolved(results As List(Of IntegrityCheckResult), involved As IEnumerable(Of Object))
        Dim recent = Breadcrumbs.RecentObjects()
        If involved IsNot Nothing Then
            For Each obj In involved.Where(Function(o) o IsNot Nothing)
                recent.Add(obj) ' the arguments of the event that was running
            Next
        End If
        If recent.Count = 0 Then Exit Sub
        For Each obj In recent.ToList()
            Dim party = TryCast(obj, PartyBase)
            If party?.MobileParty IsNot Nothing Then recent.Add(party.MobileParty)
            If party?.Settlement IsNot Nothing Then recent.Add(party.Settlement)
        Next
        For Each finding In results.SelectMany(Function(r) r.Findings)
            If finding.Target IsNot Nothing AndAlso recent.Contains(finding.Target) Then finding.Involved = True
        Next
    End Sub

    ''' <summary>All findings, worst first; within a severity the ones on objects from the last events first.</summary>
    Public Function SortedFindings(results As List(Of IntegrityCheckResult)) As List(Of IntegrityFinding)
        Return results.SelectMany(Function(r) r.Findings).
            OrderByDescending(Function(f) f.Severity).ThenByDescending(Function(f) f.Involved).ToList()
    End Function

    ''' <summary>Runs all checks. Returns Nothing when there is no campaign or this is not the game thread.</summary>
    ''' <param name="environmentOnly">Only the T0 checks: the error happened while loading, so the world is not set up yet.</param>
    Public Function RunAll(Optional environmentOnly As Boolean = False, Optional budgetMs As Double = 2000,
                           Optional involved As IEnumerable(Of Object) = Nothing) As List(Of IntegrityCheckResult)
        If Campaign.Current Is Nothing OrElse Not ExceptionContext.IsMainThread Then Return Nothing
        Dim results As New List(Of IntegrityCheckResult)
        Dim total = Stopwatch.StartNew()
        For Each check In checks.Where(Function(c) c.Environment OrElse Not environmentOnly)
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
        Try
            MarkInvolved(results, involved)
        Catch
        End Try
        Return results
    End Function

    ''' <summary>Plain-text report, worst findings first.</summary>
    Public Function Describe(results As List(Of IntegrityCheckResult)) As String
        Dim findings = SortedFindings(results)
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
        Dim report = Describe(results) & Environment.NewLine & "  time per check: " &
            String.Join(", ", results.Select(Function(r) r.Name & " " & r.Milliseconds.ToString("0.0") & " ms"))
        ExceptionContext.WriteLog(report)
        Return report
    End Function
End Module
