Imports System.Reflection
Imports System.Threading.Tasks
Imports HarmonyLib
Imports Newtonsoft.Json
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.Core
Imports TaleWorlds.Library
Imports TaleWorlds.Localization
Imports TaleWorlds.SaveSystem
Imports TaleWorlds.SaveSystem.Save

''' <summary>
''' "Save the game" from the error window. The normal save pipeline (SaveHandler.SaveTick) runs on the campaign
''' tick, which cannot run while the modal error window is open, so the save is written directly.
''' </summary>
Public Module EmergencySave
    ''' <summary>Metadata entry written into every emergency save. Value: "BEW &lt;version&gt;;&lt;exception&gt;".</summary>
    Public Const MetaDataKey As String = "BEW.EmergencySave"
    ''' <summary>Written when the advisor said "Do not save": the file is a copy for a bug report, not a save to play on. Value: the reasons.</summary>
    Public Const ForensicMetaDataKey As String = "BEW.Forensic"

    Private Function DescribeException(ex As Exception) As String
        Dim text = "BEW " & GetVersionString() & ";"
        If ex IsNot Nothing Then text &= ex.GetType().FullName & ": " & ex.Message
        Return text.Replace(vbCr, " ").Replace(vbLf, " ")
    End Function
    ''' <summary>A name that does not exist yet, e.g. BEW_emergency_20261201_143005 (with _FORENSIC when the advisor said "Do not save").</summary>
    Public Function GetDefaultName(Optional forensic As Boolean = False) As String
        Dim baseName = "BEW_emergency_" & DateTime.Now.ToString("yyyyMMdd_HHmmss") & If(forensic, "_FORENSIC", "")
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
                MsgBox(New TextObject("{=BewEmergencySaveBadName}This name cannot be used as a file name.").ToString(), MsgBoxStyle.Critical)
                Return False
            End If
            ' The file driver opens with FileMode.Create: an existing save would be replaced without a warning,
            ' and a good save must never be overwritten by a snapshot of a broken session.
            If MBSaveLoad.IsSaveGameFileExists(filename) Then
                MsgBox(New TextObject("{=BewEmergencySaveExists}A save with this name already exists. Choose a new name: the emergency save never overwrites an existing save.").ToString(), MsgBoxStyle.Critical)
                Return False
            End If
            Dim behaviorProblems = RefreshBehaviorData()
            Dim campaignSaveMetaData = Campaign.Current.SaveHandler.GetSaveMetaData()

            Dim getSaveMetaData = GetType(MBSaveLoad).GetMethod("GetSaveMetaData", BindingFlags.NonPublic Or BindingFlags.Static)
            Dim saveMetaData As MetaData = getSaveMetaData.Invoke(Nothing, {campaignSaveMetaData})
            saveMetaData(MetaDataKey) = DescribeException(ErrorWindow.exceptionData)
            If ErrorWindow.IsForensicSave() Then
                saveMetaData(ForensicMetaDataKey) = String.Join(" | ", ErrorWindow.Context.SaveAdvice.Reasons).Replace(vbCr, " ").Replace(vbLf, " ")
            End If

            Dim saveDriverField = GetType(MBSaveLoad).GetField("_saveDriver", BindingFlags.NonPublic Or BindingFlags.Static)
            Dim saveDriver As ISaveDriver = CType(saveDriverField.GetValue(Nothing), ISaveDriver)

            ' Game.Save lets every game handler prepare before the save and restore afterwards.
            Dim handlers = GetGameHandlers()
            For Each handler In handlers
                Try
                    handler.OnBeforeSave()
                Catch ex As Exception
                    behaviorProblems.Add("GameHandler " & handler.GetType().FullName & ".OnBeforeSave: " & ex.Message)
                End Try
            Next
            Dim message As String = Nothing
            Dim result As SaveResult
            Try
                Dim output = SaveManager.Save(Game.Current, saveMetaData, filename, saveDriver)
                result = WaitForResult(output, message)
            Finally
                For Each handler In handlers
                    Try
                        handler.OnAfterSave()
                    Catch ex As Exception
                        behaviorProblems.Add("GameHandler " & handler.GetType().FullName & ".OnAfterSave: " & ex.Message)
                    End Try
                Next
            End Try
            If result <> SaveResult.Success Then
                MsgBox("error while saving! " & result.ToString() & vbCrLf & message, MsgBoxStyle.Critical)
                Return False
            End If
            ' Read the header back: a missing or unreadable header means the file on disk is not usable.
            Dim written As MetaData = Nothing
            Try
                written = SaveManager.LoadMetaData(filename, saveDriver)
            Catch
            End Try
            If written Is Nothing OrElse written(MetaDataKey) Is Nothing Then
                MsgBox(New TextObject("{=BewEmergencySaveUnreadable}The save was written but its header cannot be read back. Do not rely on this save.").ToString(), MsgBoxStyle.Critical)
                Return False
            End If
            WriteReport(filename, behaviorProblems)
            If behaviorProblems.Count > 0 Then
                MsgBox(New TextObject("{=BewEmergencySaveBehaviorsFailed}The game was saved, but the data of these campaign behaviors could not be saved (they will start fresh when this save is loaded). The mod that owns them is a likely cause of the crash:").ToString() &
                       vbCrLf & vbCrLf & String.Join(vbCrLf, behaviorProblems), MsgBoxStyle.Exclamation)
            End If
            Return True
        Catch ex As Exception
            MsgBox("error while saving! " + vbCrLf + ex.Message, MsgBoxStyle.Critical)
            Return False
        End Try
    End Function

    ''' <summary>
    ''' Does what CampaignBehaviorManager.OnBeforeSave does before a normal save: clear the behavior data store and
    ''' let every behavior write its data again (SyncData). The store is emptied right after a game is loaded, so
    ''' without this an emergency save has no behavior data at all (or stale data from the last normal save).
    ''' Unlike the game, one failing behavior does not stop the others. The whole OnBeforeSave event is not fired:
    ''' its other listeners are mod code too.
    ''' Returns one line per behavior that failed, or the reason the refresh could not run.
    ''' </summary>
    Private Function RefreshBehaviorData() As List(Of String)
        Dim problems As New List(Of String)
        Try
            Dim manager = Campaign.Current.CampaignBehaviorManager
            Dim behaviors = TryCast(AccessTools.Field(manager.GetType(), "_campaignBehaviors")?.GetValue(manager), IEnumerable(Of CampaignBehaviorBase))
            Dim store = AccessTools.Field(manager.GetType(), "_campaignBehaviorDataStore")?.GetValue(manager)
            Dim clear = If(store Is Nothing, Nothing, AccessTools.Method(store.GetType(), "ClearBehaviorData"))
            Dim saveOne = If(store Is Nothing, Nothing, AccessTools.Method(store.GetType(), "SaveBehaviorData"))
            If behaviors Is Nothing OrElse clear Is Nothing OrElse saveOne Is Nothing Then
                problems.Add("(behavior data store not found in this game version: behavior data may be missing or stale)")
                Return problems
            End If
            clear.Invoke(store, Nothing)
            For Each behavior In behaviors.ToList()
                Try
                    saveOne.Invoke(store, {behavior})
                Catch ex As Exception
                    Dim cause = If(TryCast(ex, TargetInvocationException)?.InnerException, ex)
                    problems.Add(behavior.StringId & " (" & behavior.GetType().Assembly.GetName().Name & "): " & cause.GetType().Name & ": " & cause.Message)
                End Try
            Next
        Catch ex As Exception
            problems.Add("(could not refresh behavior data: " & ex.Message & ")")
        End Try
        Return problems
    End Function

    ''' <summary>
    ''' Writes &lt;save name&gt;.bew.json next to the save: what crashed and which data could not be saved. The game
    ''' only lists *.sav files, so the report does not show up in the load menu.
    ''' </summary>
    Private Sub WriteReport(filename As String, problems As List(Of String))
        Try
            Dim ex = ErrorWindow.exceptionData
            Dim report As New Dictionary(Of String, Object) From {
                {"Save", filename},
                {"Time", DateTime.Now.ToString("o")},
                {"BewVersion", GetVersionString()},
                {"ExceptionType", ex?.GetType().FullName},
                {"Message", ex?.Message},
                {"StackTrace", ex?.ToString()},
                {"Context", ErrorWindow.Context},
                {"SaveProblems", problems}
            }
            Dim savePath = FileDriver.GetSaveFilePath(filename & ".sav").FileFullPath
            IO.File.WriteAllText(IO.Path.ChangeExtension(savePath, ".bew.json"), JsonConvert.SerializeObject(report, Formatting.Indented))
        Catch e As Exception
            Console.WriteLine("BetterExceptionWindow: could not write the emergency save report: " & e.Message)
        End Try
    End Sub

    Private Function GetGameHandlers() As List(Of GameHandler)
        Try
            Dim system = AccessTools.Field(GetType(Game), "_gameEntitySystem")?.GetValue(Game.Current)
            Dim components = If(system Is Nothing, Nothing, AccessTools.Property(system.GetType(), "Components")?.GetValue(system))
            Dim list = TryCast(components, IEnumerable)
            If list IsNot Nothing Then Return list.OfType(Of GameHandler)().ToList()
        Catch
        End Try
        Return New List(Of GameHandler)
    End Function

    ''' <summary>
    ''' The default driver (AsyncFileSaveDriver) writes the file on a background task, and SaveOutput.Result reads
    ''' Success until that task finishes. Block until the file is really written, so the player cannot quit while
    ''' a half-written (truncated) save is on disk.
    ''' </summary>
    Private Function WaitForResult(output As SaveOutput, ByRef message As String) As SaveResult
        Dim taskField = GetType(SaveOutput).GetField("_continuingTask", BindingFlags.NonPublic Or BindingFlags.Instance)
        Dim task = If(taskField Is Nothing, Nothing, TryCast(taskField.GetValue(output), Task(Of SaveResultWithMessage)))
        If task Is Nothing Then
            ' Finished synchronously (or failed before writing).
            If output.Errors IsNot Nothing Then message = String.Join(vbCrLf, output.Errors.Select(Function(e) e.Message))
            Return output.Result
        End If
        If Not task.Wait(TimeSpan.FromMinutes(2)) Then
            message = "The save file is still being written after 2 minutes. Do not trust it until the game has finished writing it."
            Return SaveResult.GeneralFailure
        End If
        If task.IsFaulted Then
            message = task.Exception?.GetBaseException()?.Message
            Return SaveResult.GeneralFailure
        End If
        message = task.Result.Message
        Return task.Result.SaveResult
    End Function
End Module
