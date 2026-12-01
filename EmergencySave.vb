Imports System.Reflection
Imports TaleWorlds.Core
Imports TaleWorlds.SaveSystem

''' <summary>
''' "Save the game" from the error window. The normal save pipeline (SaveHandler.SaveTick) runs on the campaign
''' tick, which cannot run while the modal error window is open, so the save is written directly.
''' </summary>
Public Module EmergencySave
    Public Function Save(filename As String) As Boolean
        Try
            If Game.Current Is Nothing OrElse Game.Current.GameType Is Nothing Then
                MsgBox("Unable to save as this is not a campaign!", MsgBoxStyle.Critical)
                Return False
            End If
            Dim campaignSaveMetaData = TaleWorlds.CampaignSystem.Campaign.Current.SaveHandler.GetSaveMetaData()

            Dim getSaveMetaData = GetType(MBSaveLoad).GetMethod("GetSaveMetaData", BindingFlags.NonPublic Or BindingFlags.Static)
            Dim saveMetaData As MetaData = getSaveMetaData.Invoke(Nothing, {campaignSaveMetaData})

            Dim saveDriverField = GetType(MBSaveLoad).GetField("_saveDriver", BindingFlags.NonPublic Or BindingFlags.Static)
            Dim saveDriver As ISaveDriver = CType(saveDriverField.GetValue(Nothing), ISaveDriver)

            Return SaveManager.Save(Game.Current, saveMetaData, filename, saveDriver).Successful = True
        Catch ex As Exception
            MsgBox("error while saving! " + vbCrLf + ex.Message, MsgBoxStyle.Critical)
            Return False
        End Try
    End Function
End Module
