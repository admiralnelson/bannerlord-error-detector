Imports System.Threading
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.GameState
Imports TaleWorlds.Core
Imports TaleWorlds.MountAndBlade
Imports Debug = TaleWorlds.Library.Debug

''' <summary>
''' What the game was doing when an exception was caught. Captured before the error window opens; every field is
''' read defensively (a failing read leaves its default) so capturing can never throw.
''' </summary>
Public Class ExceptionContext
    Public Property Site As CatchSite
    Public Property OnMainThread As Boolean
    ''' <summary>Type name of the active game state (MapState, MissionState, a loading state...), or "".</summary>
    Public Property GameState As String = ""
    Public Property HasCampaign As Boolean
    Public Property InMission As Boolean
    ''' <summary>Id of the open game menu on the campaign map, or "".</summary>
    Public Property GameMenu As String = ""
    Public Property InPlayerEncounter As Boolean
    Public Property IsSaving As Boolean

    Private Shared mainThreadId As Integer = -1

    ''' <summary>Called once from the main thread (Main.OnSubModuleLoad).</summary>
    Public Shared Sub RegisterMainThread()
        mainThreadId = Thread.CurrentThread.ManagedThreadId
    End Sub

    Public Shared Function Capture(ex As Exception, site As CatchSite) As ExceptionContext
        Dim context As New ExceptionContext With {
            .Site = site,
            .OnMainThread = (mainThreadId = -1 OrElse Thread.CurrentThread.ManagedThreadId = mainThreadId)
        }
        Try
            context.GameState = If(GameStateManager.Current?.ActiveState?.GetType().Name, "")
        Catch
        End Try
        Try
            context.InMission = Mission.Current IsNot Nothing
        Catch
        End Try
        Try
            Dim current = Campaign.Current
            context.HasCampaign = current IsNot Nothing
            If current IsNot Nothing Then
                context.InPlayerEncounter = current.PlayerEncounter IsNot Nothing
                context.IsSaving = current.SaveHandler IsNot Nothing AndAlso current.SaveHandler.IsSaving
                Dim map = TryCast(GameStateManager.Current?.ActiveState, MapState)
                If map IsNot Nothing AndAlso map.AtMenu Then context.GameMenu = If(map.GameMenuId, "")
            End If
        Catch
        End Try
        Return context
    End Function

    ''' <summary>One line for rgl_log and stdout.</summary>
    Public Function Describe() As String
        Return "site=" & Site.ToString() &
               " thread=" & If(OnMainThread, "main", "worker") &
               " state=" & If(GameState = "", "-", GameState) &
               " campaign=" & YesNo(HasCampaign) &
               " mission=" & YesNo(InMission) &
               " menu=" & If(GameMenu = "", "-", GameMenu) &
               " encounter=" & YesNo(InPlayerEncounter) &
               " saving=" & YesNo(IsSaving)
    End Function

    Public Sub Log()
        Dim line = "BetterExceptionWindow: exception context: " & Describe()
        Try
            Debug.Print(line)
        Catch
        End Try
        Console.WriteLine(line)
    End Sub

    Private Shared Function YesNo(value As Boolean) As String
        Return If(value, "yes", "no")
    End Function
End Class
