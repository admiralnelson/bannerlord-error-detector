Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.Actions
Imports TaleWorlds.CampaignSystem.MapEvents
Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.CampaignSystem.Settlements

''' <summary>
''' World invariants (WP4 T1/T2) for the links a half-applied campaign action leaves broken. Case ids are from
''' campaign-state-corruption.md (Bannerlord-RE docs). Every check only reads, and only flags states vanilla never
''' leaves behind: KillCharacterAction, TakePrisonerAction, Army.DisperseInternal and MapEvent.FinalizeEventAux all
''' finish by clearing exactly these links, so a link that is still set means the action was cut off.
''' </summary>
Public Module WorldChecks
    Friend Function HeroName(h As Hero) As String
        If h Is Nothing Then Return "null"
        Return h.StringId & " " & If(h.Name?.ToString(), "")
    End Function

    Friend Function PartyName(mp As MobileParty) As String
        If mp Is Nothing Then Return "null"
        Return mp.StringId
    End Function

    ''' <summary>A1, A2 (dead heroes still linked), A4 (homeless lords), H6 (prisoner state vs captor), A6 (governor).</summary>
    Public Sub CheckHeroes(sink As IntegritySink)
        Dim main = Hero.MainHero
        For Each h In Hero.DeadOrDisabledHeroes
            If h Is Nothing OrElse Not h.IsDead OrElse h Is main Then Continue For
            ' A2: MakeDead takes the hero out of their party and ends captivity.
            If h.PartyBelongedTo IsNot Nothing Then
                sink.Add("A2", HeroName(h), "still in party " & PartyName(h.PartyBelongedTo), h)
            ElseIf h.PartyBelongedToAsPrisoner IsNot Nothing Then
                sink.Add("A2", HeroName(h), "still a prisoner of " & If(h.PartyBelongedToAsPrisoner.Id, "?"), h)
            End If
            ' A1: the end of KillCharacterAction clears the spouse, the companion link and the governorship. Only heroes
            ' that went through KillCharacterAction count (it sets DeathMark, which is saved): heroes created dead for the
            ' family trees and lore (DADG's dadg_dead_lord_*) keep their living widow or widower on purpose.
            If h.DeathMark = KillCharacterAction.KillCharacterActionDetail.None Then Continue For
            Dim links As New List(Of String)
            If h.Spouse IsNot Nothing AndAlso h.Spouse.IsAlive Then links.Add("spouse of " & HeroName(h.Spouse))
            If h.CompanionOf IsNot Nothing Then links.Add("companion of clan " & h.CompanionOf.StringId)
            If h.GovernorOf IsNot Nothing Then links.Add("governor of " & h.GovernorOf.Settlement?.StringId)
            If links.Count > 0 Then sink.Add("A1", HeroName(h), String.Join(", ", links), h)
        Next

        For Each h In Hero.AllAliveHeroes
            If h Is Nothing OrElse h Is main Then Continue For
            ' H6: the prisoner state and the prison roster must agree (TakePrisonerAction / EndCaptivityAction cut off).
            If h.IsPrisoner AndAlso h.PartyBelongedToAsPrisoner Is Nothing Then
                sink.Add("H6", HeroName(h), "prisoner, but no party or settlement holds them", h)
            ElseIf h.IsPrisoner AndAlso h.PartyBelongedTo IsNot Nothing Then
                sink.Add("H6", HeroName(h), "prisoner, but still a member of " & PartyName(h.PartyBelongedTo), h)
            ElseIf Not h.IsPrisoner AndAlso h.PartyBelongedToAsPrisoner IsNot Nothing Then
                sink.Add("H6", HeroName(h), "held by " & If(h.PartyBelongedToAsPrisoner.Id, "?") & " but in state " & h.HeroState.ToString(), h)
            End If
            ' A4: an active lord is always in a party or a settlement; otherwise HeroSpawn never picks them again.
            ' The player's clan is left out (companions on issue solutions and similar are legitimately away).
            If h.HeroState = Hero.CharacterStates.Active AndAlso h.IsLord AndAlso Not h.IsChild AndAlso
               h.Clan IsNot Clan.PlayerClan AndAlso h.PartyBelongedTo Is Nothing AndAlso
               h.PartyBelongedToAsPrisoner Is Nothing AndAlso h.StayingInSettlement Is Nothing Then
                sink.Add("A4", HeroName(h), "active, but in no party, no settlement and not a prisoner", h)
            End If
            ' A6: the hero's governorship must match the town's governor.
            Dim town = h.GovernorOf
            If town IsNot Nothing AndAlso town.Governor IsNot h Then
                sink.Add("A6", HeroName(h), "governor of " & town.Settlement?.StringId & ", but that town's governor is " & HeroName(town.Governor), h)
            End If
        Next
    End Sub

    ''' <summary>P1 (party in a finished battle), P3 (one-sided army link), P4 (zombie party).</summary>
    Public Sub CheckParties(sink As IntegritySink)
        Dim liveEvents As New HashSet(Of MapEvent)
        Dim manager = Campaign.Current.MapEventManager
        If manager IsNot Nothing Then
            For Each mapEvent In manager.MapEvents
                If mapEvent IsNot Nothing Then liveEvents.Add(mapEvent)
            Next
        End If
        For Each mp In MobileParty.All
            If mp Is Nothing Then Continue For
            ' P1: FinalizeEventAux sets WaitingRemoval and then detaches every party; a party still attached to a
            ' finished or removed battle is frozen (MobilePartyAi.TickInternal returns while MapEvent is set).
            Dim mapEvent = mp.MapEvent
            If mapEvent IsNot Nothing AndAlso (mapEvent.IsFinalized OrElse (manager IsNot Nothing AndAlso Not liveEvents.Contains(mapEvent))) Then
                sink.Add("P1", PartyName(mp), If(mapEvent.IsFinalized, "its battle is finished", "its battle is no longer in the map event manager"), mp)
            End If
            ' P3: MobileParty.Army and Army.Parties are both saved and must point at each other.
            Dim arm = mp.Army
            If arm IsNot Nothing AndAlso Not arm.Parties.Contains(mp) Then
                sink.Add("P3", PartyName(mp), "follows the army of " & PartyName(arm.LeaderParty) & ", which does not list it", mp)
            End If
            ' P4: RemoveParty sets IsActive=false first; a party left inactive but still in a settlement or army is a zombie.
            If Not mp.IsActive AndAlso mp IsNot MobileParty.MainParty AndAlso (mp.CurrentSettlement IsNot Nothing OrElse arm IsNot Nothing) Then
                sink.Add("P4", PartyName(mp), "inactive, but still " & If(arm IsNot Nothing, "in an army", "in " & mp.CurrentSettlement.StringId), mp)
            End If
            ' LD1: MobileParty.PreAfterLoad initialises the war party component, whose OnInitialize calls
            ' Clan.OnWarPartyAdded on MobileParty.ActualClan: a war party without a clan throws on every load.
            If mp.WarPartyComponent IsNot Nothing AndAlso mp.ActualClan Is Nothing Then
                sink.Add("LD1", PartyName(mp), "a war party (lord, bandit or patrol) with no clan; saving it makes the save fail to load", mp)
            End If
        Next
        CheckTargetSettlements(sink)
    End Sub

    ''' <summary>
    ''' LD4: AiVisitSettlementBehavior.RefreshTheTargetingSettlementDictionary runs on load and every hour. It counts the
    ''' lords heading to each settlement in a dictionary filled from Settlement.All (towns, castles and villages only),
    ''' so a lord heading to a settlement of its own faction that is not in it throws KeyNotFoundException. Same
    ''' filter as the game: not inside it already, and on its own or leading its army.
    ''' </summary>
    Private Sub CheckTargetSettlements(sink As IntegritySink)
        Dim known As New HashSet(Of Settlement)(Settlement.All.Where(Function(s) s IsNot Nothing AndAlso (s.IsFortification OrElse s.IsVillage)))
        For Each lord In MobileParty.AllLordParties
            If lord Is Nothing Then Continue For
            Dim target = lord.TargetSettlement
            If target Is Nothing OrElse known.Contains(target) OrElse lord.CurrentSettlement Is target Then Continue For
            If lord.Army IsNot Nothing AndAlso lord.AttachedTo IsNot Nothing AndAlso lord.Army.LeaderParty IsNot lord Then Continue For
            If target.MapFaction IsNot lord.MapFaction Then Continue For
            sink.Add("LD4", PartyName(lord), "heading to " & PartyChecks.SettlementName(target) & ", which is not a town, castle or village the game knows", lord)
        Next
    End Sub

    ''' <summary>
    ''' T3: BanditSpawnCampaignBehavior.GetInfestedHideoutCount reads _hideouts[clan.Culture], a dictionary built from
    ''' the cultures of Hideout.All. A bandit clan that spawns around hideouts (land, culture that can have settlements:
    ''' the game's own IsBanditFaction filter) but whose culture owns no hideout throws KeyNotFoundException on every
    ''' night hour (HourlyTickClan) and when hideouts are added. Usually a mod's bandit culture.
    ''' </summary>
    Public Sub CheckBandits(sink As IntegritySink)
        Dim cultures As New HashSet(Of TaleWorlds.CampaignSystem.CultureObject)(
            Hideout.All.Where(Function(h) h?.Settlement?.Culture IsNot Nothing).Select(Function(h) h.Settlement.Culture))
        For Each bandit In Clan.BanditFactions
            If bandit Is Nothing OrElse bandit.Culture Is Nothing OrElse Not bandit.IsBanditFaction Then Continue For
            If bandit.HasNavalNavigationCapability OrElse Not bandit.Culture.CanHaveSettlement Then Continue For
            If cultures.Contains(bandit.Culture) Then Continue For
            sink.Add("T3", bandit.StringId, "culture " & bandit.Culture.StringId & " has no hideout on the map", bandit)
        Next
    End Sub

    ''' <summary>P2 (army stuck dispersing) and P10 (army without a leader).</summary>
    Public Sub CheckArmies(sink As IntegritySink)
        For Each k In Kingdom.All
            If k Is Nothing Then Continue For
            For Each arm In k.Armies
                If arm Is Nothing Then Continue For
                Dim name = "army of " & PartyName(arm.LeaderParty) & " (" & k.StringId & ")"
                ' P2: _armyIsDispersing is saved and only reset at the end of DisperseInternal.
                If arm.IsDispersing Then sink.Add("P2", name, "dispersing flag still set; it can never be disbanded", arm.LeaderParty)
                ' P10: AiVisitSettlementBehavior reads Army.LeaderPartyAndAttachedPartiesCount (LeaderParty.AttachedParties)
                ' for its members on load and every hour.
                If arm.LeaderParty Is Nothing Then sink.Add("P10", name, "has no leader party; the game reads it on load and every hour", arm)
            Next
        Next
    End Sub

    ''' <summary>A10 (eliminated kingdom with clans), A11 (eliminated clan with fiefs).</summary>
    Public Sub CheckFactions(sink As IntegritySink)
        For Each c In Clan.All
            If c IsNot Nothing AndAlso c.IsEliminated AndAlso c.Fiefs.Count > 0 Then
                sink.Add("A11", c.StringId, "eliminated, but still owns " & String.Join(", ", c.Fiefs.Take(5).Select(Function(f) f.Settlement?.StringId)), c)
            End If
        Next
        For Each k In Kingdom.All
            If k Is Nothing OrElse Not k.IsEliminated Then Continue For
            Dim alive = k.Clans.Where(Function(c) c IsNot Nothing AndAlso Not c.IsEliminated).ToList()
            If alive.Count > 0 Then
                sink.Add("A10", k.StringId, "eliminated, but still has clans " & String.Join(", ", alive.Take(5).Select(Function(c) c.StringId)), k)
            End If
        Next
    End Sub

    ''' <summary>P7: a siege whose besieger camp has no leader party (Settlement.AfterLoad ends it on the next load).</summary>
    Public Sub CheckSieges(sink As IntegritySink)
        For Each s In Settlement.All
            Dim siege = s?.SiegeEvent
            If siege IsNot Nothing AndAlso siege.BesiegerCamp?.LeaderParty Is Nothing Then
                sink.Add("P7", PartyChecks.SettlementName(s), "under siege, but the besieger camp has no leader party", s)
            End If
        Next
    End Sub
End Module
