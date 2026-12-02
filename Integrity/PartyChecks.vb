Imports TaleWorlds.CampaignSystem.Party
Imports TaleWorlds.CampaignSystem.Settlements

''' <summary>Integrity checks on mobile parties.</summary>
Public Module PartyChecks
    ''' <summary>
    ''' P9: a garrison party that is not inside its settlement. The fief still points at it (Fief.GarrisonPartyComponent
    ''' is a cached reference, not a lookup), so AI code that rates the fief reads its morale, and
    ''' DefaultPartyMoraleModel passes the party's null CurrentSettlement to SettlementHelper.IsGarrisonStarving:
    ''' NullReferenceException on every AI hourly tick of every lord that considers the fief.
    ''' </summary>
    Public Sub CheckGarrisons(sink As IntegritySink)
        Dim seen As New HashSet(Of MobileParty)
        For Each party In MobileParty.AllGarrisonParties
            If party IsNot Nothing AndAlso seen.Add(party) Then CheckGarrison(sink, party, party.GarrisonPartyComponent?.Settlement)
        Next
        ' Also from the fief side: a fief can point at a garrison that is no longer in the garrison list.
        For Each fief In Town.AllFiefs
            Dim party = fief.GarrisonParty
            If party IsNot Nothing AndAlso seen.Add(party) Then CheckGarrison(sink, party, fief.Settlement)
        Next
    End Sub

    Private Sub CheckGarrison(sink As IntegritySink, party As MobileParty, home As Settlement)
        If Not party.IsActive Then Exit Sub
        Dim current = party.CurrentSettlement
        If current Is home AndAlso current IsNot Nothing Then Exit Sub
        sink.Add("P9", party.StringId & " (garrison of " & SettlementName(home) & ")",
            "current settlement: " & If(current Is Nothing, "none", SettlementName(current)), party)
    End Sub

    Friend Function SettlementName(settlement As Settlement) As String
        If settlement Is Nothing Then Return "null"
        Return settlement.StringId & " " & If(settlement.Name?.ToString(), "")
    End Function
End Module
