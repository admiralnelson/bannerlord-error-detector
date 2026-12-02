Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.CampaignSystem.Roster
Imports TaleWorlds.CampaignSystem.Settlements
Imports TaleWorlds.Core

''' <summary>
''' WP4 T4: data that crashes the game engine (native code, no managed stack) once it is drawn or path-found, usually
''' left by a removed or updated mod. Case ids are from native-crash-paths.md (N) and campaign-state-corruption.md (M).
''' Nothing here calls into the engine: positions are read raw and checked before anything could reach the navmesh.
''' </summary>
Public Module NativeRiskChecks
    ''' <summary>
    ''' N1: a clan or kingdom banner whose background id is not registered. BannerVisual passes the null mesh name to
    ''' Mesh.GetFromResource and calls CreateCopy without a null check (unknown icons are skipped, backgrounds not).
    ''' </summary>
    Public Sub CheckBanners(sink As IntegritySink)
        Dim manager = BannerManager.Instance
        If manager Is Nothing Then Exit Sub
        Dim seen As New HashSet(Of Banner)
        Dim check = Sub(banner As Banner, owner As String, target As Object)
                        If banner Is Nothing OrElse Not seen.Add(banner) Then Exit Sub
                        Dim data = banner.BannerDataList
                        If data Is Nothing OrElse data.Count = 0 OrElse data(0) Is Nothing Then Exit Sub
                        If manager.GetBackgroundMeshName(data(0).MeshId) Is Nothing Then
                            sink.Add("N1", owner, "banner background id " & data(0).MeshId & " is not registered", target)
                        End If
                    End Sub
        For Each c In Clan.All
            If c IsNot Nothing Then check(c.Banner, "clan " & c.StringId, c)
        Next
        For Each k In Kingdom.All
            If k IsNot Nothing Then check(k.Banner, "kingdom " & k.StringId, k)
        Next
    End Sub

    ''' <summary>
    ''' M2: troops from a removed mod (stub CharacterObjects) in party and settlement rosters; nothing removes them on
    ''' load. N2: ready troops whose equipment holds stub items; troop equipment is not cleaned like hero equipment,
    ''' and a stub item has no mesh name for the engine.
    ''' </summary>
    Public Sub CheckRosters(sink As IntegritySink)
        Dim checkedTroops As New HashSet(Of CharacterObject)
        Dim scan = Sub(roster As TroopRoster, owner As String, target As Object)
                       If roster Is Nothing Then Exit Sub
                       For Each element In roster.GetTroopRoster()
                           Dim troop = element.Character
                           If troop Is Nothing OrElse troop.IsHero OrElse Not checkedTroops.Add(troop) Then Continue For
                           If Not troop.IsReady Then
                               sink.Add("M2", troop.StringId, "stub troop (its mod is not loaded), for example in " & owner, target)
                               Continue For
                           End If
                           Dim stub = StubItemOf(troop)
                           If stub IsNot Nothing Then sink.Add("N2", troop.StringId, "equipment holds stub item " & stub & ", for example in " & owner, target)
                       Next
                   End Sub
        For Each mp In MobileParty.All
            If mp?.Party Is Nothing Then Continue For
            scan(mp.MemberRoster, mp.StringId, mp)
            scan(mp.PrisonRoster, mp.StringId, mp)
        Next
        For Each s In Settlement.All
            If s?.Party Is Nothing Then Continue For
            scan(s.Party.MemberRoster, s.StringId, s)
            scan(s.Party.PrisonRoster, s.StringId, s)
        Next
    End Sub

    Private Function StubItemOf(troop As CharacterObject) As String
        For Each equipment In troop.BattleEquipments.Concat(troop.CivilianEquipments)
            If equipment Is Nothing Then Continue For
            For slot = 0 To Equipment.EquipmentSlotLength - 1
                Dim item = equipment(slot).Item
                If item IsNot Nothing AndAlso Not item.IsReady Then Return item.StringId
            Next
        Next
        Return Nothing
    End Function

    ''' <summary>
    ''' N6/N7: a hero whose template character (race, gender, equipment come from it on load) is a stub. The saved
    ''' body keys are then decoded against another race's tables.
    ''' </summary>
    Public Sub CheckHeroTemplates(sink As IntegritySink)
        For Each h In Hero.AllAliveHeroes
            Dim template = h?.CharacterObject?.OriginalCharacter
            If template IsNot Nothing AndAlso Not template.IsReady Then
                sink.Add("N6", WorldChecks.HeroName(h), "template " & template.StringId & " is a stub (its mod is not loaded)", h)
            End If
        Next
    End Sub

    ''' <summary>N8: a party position that is NaN or infinite; navmesh queries and rendering take it unchecked.</summary>
    Public Sub CheckPositions(sink As IntegritySink)
        For Each mp In MobileParty.All
            If mp Is Nothing Then Continue For
            Dim position = mp.Position
            If Single.IsNaN(position.X) OrElse Single.IsNaN(position.Y) OrElse Single.IsInfinity(position.X) OrElse Single.IsInfinity(position.Y) Then
                sink.Add("N8", WorldChecks.PartyName(mp), "position is " & position.X & ", " & position.Y, mp)
            End If
        Next
    End Sub
End Module
