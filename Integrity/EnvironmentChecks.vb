Imports HarmonyLib
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.Core
Imports TaleWorlds.ModuleManager
Imports TaleWorlds.SaveSystem

''' <summary>
''' WP4 T0: the environment of the campaign (modules, save definitions, behavior keys). None of this changes while a
''' campaign is running, so the findings are computed once per campaign and replayed on later runs. Case ids are from
''' save-system.md (D/S/C) and campaign-state-corruption.md (M).
''' </summary>
Public Module EnvironmentChecks
    Private NotInheritable Class CachedFinding
        Public RuleId As String
        Public Subject As String
        Public Detail As String
    End Class

    Private cachedFor As WeakReference = Nothing
    Private cached As List(Of CachedFinding) = Nothing

    Public Sub CheckEnvironment(sink As IntegritySink)
        Dim current = Campaign.Current
        If cached Is Nothing OrElse cachedFor Is Nothing OrElse cachedFor.Target IsNot current Then
            Dim found As New List(Of CachedFinding)
            Dim add = Sub(ruleId As String, subject As String, detail As String)
                          found.Add(New CachedFinding With {.RuleId = ruleId, .Subject = subject, .Detail = detail})
                      End Sub
            ' Each part on its own: one that cannot run (a renamed field after a game update) must not hide the others.
            Try
                CheckSaveDefinitions(add)
            Catch
            End Try
            Try
                CheckBehaviorKeys(current, add)
            Catch
            End Try
            Try
                CheckRemovedModules(current, add)
            Catch
            End Try
            cached = found
            cachedFor = New WeakReference(current)
        End If
        For Each finding In cached
            sink.Add(finding.RuleId, finding.Subject, finding.Detail)
        Next
    End Sub

    ''' <summary>D6: errors in the save definitions (duplicate [SaveableField] ids...). SaveManager refuses every save.</summary>
    Private Sub CheckSaveDefinitions(add As Action(Of String, String, String))
        Dim field = AccessTools.Field(GetType(SaveManager), "_definitionContext")
        Dim context = TryCast(field?.GetValue(Nothing), Definition.DefinitionContext)
        If context Is Nothing Then Exit Sub
        For Each [error] In context.Errors.Take(20)
            add("D6", "save definitions", [error])
        Next
    End Sub

    ''' <summary>
    ''' S14: two campaign behaviors with the same StringId (the class name; the namespace is ignored). The data store
    ''' keeps one record per key, so one mod's data is lost and both behaviors load the same records.
    ''' C3: a mod behavior whose name contains another behavior's name. A behavior with no saved key yet (added to a
    ''' running campaign) binds the first saved key that contains its type name.
    ''' </summary>
    Private Sub CheckBehaviorKeys(current As Campaign, add As Action(Of String, String, String))
        Dim behaviors = current.CampaignBehaviorManager.GetBehaviors(Of CampaignBehaviorBase)().Where(Function(b) b IsNot Nothing).ToList()
        For Each group In behaviors.GroupBy(Function(b) b.StringId).Where(Function(g) g.Count() > 1)
            add("S14", group.Key, String.Join(", ", group.Select(Function(b) b.GetType().FullName & " (" & b.GetType().Assembly.GetName().Name & ")")))
        Next
        Dim isGame = Function(b As CampaignBehaviorBase) b.GetType().Assembly.GetName().Name.StartsWith("TaleWorlds.") OrElse
                                                         b.GetType().Assembly.GetName().Name = "SandBox" OrElse
                                                         b.GetType().Assembly.GetName().Name = "StoryMode" OrElse
                                                         b.GetType().Assembly.GetName().Name.StartsWith("NavalDLC")
        Dim names = behaviors.Select(Function(b) b.GetType()).Distinct().ToList()
        For Each outer In names
            For Each inner In names
                If inner Is outer OrElse inner.Name.Length >= outer.Name.Length Then Continue For
                If Not outer.Name.Contains(inner.Name) Then Continue For
                Dim innerBehavior = behaviors.First(Function(b) b.GetType() Is inner)
                ' Only a NEW behavior (no saved key yet) takes a foreign key, and the game's behaviors are in every campaign
                ' from the start, so the risk needs a mod behavior as the shorter name.
                If isGame(innerBehavior) Then Continue For
                add("C3", outer.Name, "contains " & inner.Name & " (" & inner.Assembly.GetName().Name & "); a new " & inner.Name &
                    " could take " & outer.Name & "'s saved data")
            Next
        Next
    End Sub

    ''' <summary>
    ''' M6: modules this campaign was played with that are not loaded now. Their items, troops and templates stay in
    ''' the save as stubs, which nothing nulls out (UnregisterNonReadyObjects leaves the references).
    ''' </summary>
    Private Sub CheckRemovedModules(current As Campaign, add As Action(Of String, String, String))
        Dim used = current.PreviouslyUsedModules
        If used Is Nothing OrElse used.Count = 0 Then Exit Sub
        Dim active = New HashSet(Of String)(ModuleHelper.GetActiveModules().Select(Function(m) m.Id), StringComparer.OrdinalIgnoreCase)
        Dim lastVersion As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        For Each entry In used
            For Each code In If(entry, "").Split({MBSaveLoad.ModuleCodeSeperator}, StringSplitOptions.RemoveEmptyEntries)
                Dim parts = code.Split({MBSaveLoad.ModuleVersionSeperator}, 2)
                lastVersion(parts(0)) = If(parts.Length > 1, parts(1), "")
            Next
        Next
        For Each pair In lastVersion.Where(Function(p) Not active.Contains(p.Key)).OrderBy(Function(p) p.Key)
            add("M6", pair.Key, "used earlier in this campaign" & If(pair.Value = "", "", " (version " & pair.Value & ")") & ", not loaded now")
        Next
    End Sub
End Module
