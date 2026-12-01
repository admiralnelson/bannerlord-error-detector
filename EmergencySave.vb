Imports System.Reflection
Imports TaleWorlds.Core
Imports TaleWorlds.SaveSystem

''' <summary>
''' "Save the game" from the error window. The normal save pipeline (SaveHandler.SaveTick) runs on the campaign
''' tick, which cannot run while the modal error window is open, so the save is written directly.
''' </summary>
Public Module EmergencySave
    ''' <summary>A name that does not exist yet, e.g. BEW_emergency_20261201_143005.</summary>
    Public Function GetDefaultName() As String
        Dim baseName = "BEW_emergency_" & DateTime.Now.ToString("yyyyMMdd_HHmmss")
        Dim name = baseName
        Dim i = 2
        Try
            While MBSaveLoad.IsSaveGameFileExists(name)
                name = baseName & "_" & i
                i += 1
            End While
        Catch
        End Try
        Return name
    End Function

    Public Function Save(filename As String) As Boolean
        Try
            If Game.Current Is Nothing OrElse Game.Current.GameType Is Nothing Then
                MsgBox("Unable to save as this is not a campaign!", MsgBoxStyle.Critical)
                Return False
            End If
            If String.IsNullOrWhiteSpace(filename) OrElse filename.IndexOfAny(IO.Path.GetInvalidFileNameChars()) >= 0 Then
                MsgBox(New TaleWorlds.Localization.TextObject("{=BewEmergencySaveBadName}This name cannot be used as a file name.").ToString(), MsgBoxStyle.Critical)
                Return False
            End If
            ' The file driver opens with FileMode.Create: an existing save would be replaced without a warning,
            ' and a good save must never be overwritten by a snapshot of a broken session.
            If MBSaveLoad.IsSaveGameFileExists(filename) Then
                MsgBox(New TaleWorlds.Localization.TextObject("{=BewEmergencySaveExists}A save with this name already exists. Choose a new name: the emergency save never overwrites an existing save.").ToString(), MsgBoxStyle.Critical)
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
