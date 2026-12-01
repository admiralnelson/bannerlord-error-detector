Imports System.Security.Cryptography
Imports System.Text

''' <summary>
''' A campaign is "tainted" once an exception was swallowed while it was running ("Attempt to continue" or an
''' ignored repeat). The interrupted game logic is left half-applied and nothing is rolled back, so saves made
''' afterwards may contain broken world state.
''' </summary>
Public Module SessionTaint
    Private taintedCampaign As WeakReference = Nothing
    Private swallowedCount As Integer = 0
    Private lastHash As String = ""
    Private culpritModule As String = ""
    ''' <summary>Original save name -> the new slot it was redirected to, for the current tainted campaign.</summary>
    Private ReadOnly redirects As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

    ''' <summary>True when the current campaign had an exception swallowed.</summary>
    Public ReadOnly Property IsTainted As Boolean
        Get
            Dim current = TaleWorlds.CampaignSystem.Campaign.Current
            Return current IsNot Nothing AndAlso taintedCampaign IsNot Nothing AndAlso taintedCampaign.Target Is current
        End Get
    End Property

    ''' <summary>Records a swallowed exception. Does nothing outside a campaign.</summary>
    Public Sub Mark(ex As Exception, hash As String)
        Dim current = TaleWorlds.CampaignSystem.Campaign.Current
        If current Is Nothing Then Exit Sub
        If Not IsTainted Then
            taintedCampaign = New WeakReference(current)
            swallowedCount = 0
            redirects.Clear()
        End If
        swallowedCount += 1
        lastHash = ShortHash(hash)
        culpritModule = FindCulprit(ex)
    End Sub

    ''' <summary>The BEW.Tainted value of the save being loaded (BEW.EmergencySave counts too), or Nothing.</summary>
    Private loadedSaveMarker As String = Nothing

    ''' <summary>
    ''' Remembers whether the save being loaded was tainted. Loading builds a new campaign object, so without this
    ''' a tainted save could be "cleaned" by loading it and saving again.
    ''' </summary>
    <HarmonyLib.HarmonyPatch(GetType(TaleWorlds.Core.MBSaveLoad), "LoadSaveGameData")>
    Public Class LoadedSavePatch
        Private Shared Sub Postfix(__result As TaleWorlds.SaveSystem.Load.LoadResult)
            Try
                loadedSaveMarker = Nothing
                Dim meta = __result?.MetaData
                If meta Is Nothing Then Exit Sub
                If meta(MetaDataKey) IsNot Nothing Then
                    loadedSaveMarker = meta(MetaDataKey)
                ElseIf meta(EmergencySave.MetaDataKey) IsNot Nothing Then
                    loadedSaveMarker = ";1;" ' an emergency save without a taint entry (older BEW): tainted, details unknown
                End If
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: could not read the loaded save's metadata: " & ex.Message)
            End Try
        End Sub
    End Class

    ''' <summary>Called from Main.OnGameLoaded: carries the taint of the loaded save over to the loaded campaign.</summary>
    Public Sub OnCampaignLoaded()
        Dim marker = loadedSaveMarker
        loadedSaveMarker = Nothing
        Dim current = TaleWorlds.CampaignSystem.Campaign.Current
        If marker Is Nothing OrElse current Is Nothing Then Exit Sub
        Dim parts = marker.Split(";"c)
        taintedCampaign = New WeakReference(current)
        redirects.Clear()
        lastHash = If(parts.Length > 0, parts(0), "")
        Dim count As Integer
        swallowedCount = If(parts.Length > 1 AndAlso Integer.TryParse(parts(1), count), count, 1)
        culpritModule = If(parts.Length > 2, parts(2), "")
        Dim warning = New TaleWorlds.Localization.TextObject("{=BewTaintedSaveLoaded}Better Exception Window: this save was made after an error was ignored, so its state may be broken. Saves that would overwrite an existing save go to a new slot instead.").ToString()
        TaleWorlds.Library.InformationManager.DisplayMessage(New TaleWorlds.Library.InformationMessage(warning, TaleWorlds.Library.Color.FromUint(&HFFFF8800UI)))
        Console.WriteLine(warning)
    End Sub

    ''' <summary>"&lt;hash of last exception&gt;;&lt;swallowed count&gt;;&lt;culprit assembly&gt;"</summary>
    Public Function Describe() As String
        Return lastHash & ";" & swallowedCount & ";" & culpritModule
    End Function

    ''' <summary>Metadata entry written into saves made from a tainted campaign. Value: <see cref="Describe"/>.</summary>
    Public Const MetaDataKey As String = "BEW.Tainted"

    ''' <summary>
    ''' MBSaveLoad.GetSaveMetaData builds the metadata of every save: normal saves, autosaves, quicksaves and BEW's
    ''' emergency save. Later loads, BEW and save tools can then tell that the save may hold broken world state.
    ''' </summary>
    <HarmonyLib.HarmonyPatch(GetType(TaleWorlds.Core.MBSaveLoad), "GetSaveMetaData")>
    Public Class SaveMetaDataPatch
        Private Shared Sub Postfix(ByRef __result As TaleWorlds.SaveSystem.MetaData)
            Try
                If __result IsNot Nothing AndAlso IsTainted Then __result(MetaDataKey) = Describe()
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: could not write the taint marker: " & ex.Message)
            End Try
        End Sub
    End Class

    ''' <summary>
    ''' Every campaign save (save as, quicksave, autosave, Ironman) ends in MBSaveLoad.OverwriteSaveAux. In a tainted
    ''' campaign a save that would replace an existing file is written to a new slot instead, so the last good save
    ''' is kept, and the player is warned.
    ''' </summary>
    <HarmonyLib.HarmonyPatch(GetType(TaleWorlds.Core.MBSaveLoad), "OverwriteSaveAux")>
    Public Class RedirectSavePatch
        Private Shared Sub Prefix(ByRef saveName As String)
            Try
                If Not IsTainted OrElse String.IsNullOrEmpty(saveName) Then Exit Sub
                ' Files written after the taint may be overwritten again (quicksave, autosave rotation).
                If redirects.ContainsValue(saveName) Then Exit Sub
                If Not TaleWorlds.Core.MBSaveLoad.IsSaveGameFileExists(saveName) Then Exit Sub
                Dim original = saveName
                Dim candidate As String = Nothing
                If Not redirects.TryGetValue(original, candidate) Then
                    Dim baseName = original & "_BEW_" & DateTime.Now.ToString("yyyyMMdd_HHmmss")
                    candidate = baseName
                    Dim i = 2
                    While TaleWorlds.Core.MBSaveLoad.IsSaveGameFileExists(candidate)
                        candidate = baseName & "_" & i
                        i += 1
                    End While
                    redirects(original) = candidate
                End If
                saveName = candidate
                Dim warning = New TaleWorlds.Localization.TextObject("{=BewTaintedSaveRedirected}Better Exception Window: this campaign continued after an error, so its state may be broken. To keep your previous save, the game was saved as ""{NEW}"" instead of overwriting ""{OLD}"".") _
                    .SetTextVariable("NEW", candidate).SetTextVariable("OLD", original).ToString()
                TaleWorlds.Library.InformationManager.DisplayMessage(New TaleWorlds.Library.InformationMessage(warning, TaleWorlds.Library.Color.FromUint(&HFFFF8800UI)))
                Console.WriteLine(warning)
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: could not redirect the save: " & ex.Message)
            End Try
        End Sub
    End Class

    Private Function ShortHash(text As String) As String
        Using md5 = System.Security.Cryptography.MD5.Create()
            Dim bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(If(text, "")))
            Return BitConverter.ToString(bytes, 0, 4).Replace("-", "").ToLowerInvariant()
        End Using
    End Function

    ''' <summary>Assembly of the top stack frame that is neither the game, the runtime, Harmony nor BEW.</summary>
    Private Function FindCulprit(ex As Exception) As String
        Try
            Dim own = GetType(SessionTaint).Assembly
            For Each frame In New StackTrace(ExceptionRouter.Unwrap(ex), False).GetFrames()
                Dim asm = frame.GetMethod()?.DeclaringType?.Assembly
                If asm Is Nothing OrElse asm Is own Then Continue For
                Dim name = asm.GetName().Name
                If name.StartsWith("TaleWorlds.") OrElse name = "SandBox" OrElse name.StartsWith("SandBox.") OrElse
                   name.StartsWith("StoryMode") OrElse name = "mscorlib" OrElse name.StartsWith("System") OrElse
                   name = "0Harmony" OrElse name.StartsWith("Microsoft.") Then Continue For
                Return name
            Next
        Catch
        End Try
        Return ""
    End Function
End Module
