Imports System.ComponentModel
Imports System.IO
Imports System.Net
Imports System.Reflection
Imports System.Text
Imports System.Threading
Imports System.Windows.Forms
Imports HarmonyLib
Imports Newtonsoft.Json.Linq
Imports TaleWorlds
Imports TaleWorlds.Core
Imports TaleWorlds.DotNet
Imports TaleWorlds.Engine
Imports TaleWorlds.InputSystem
Imports TaleWorlds.MountAndBlade
Imports TaleWorlds.MountAndBlade.View

Namespace Global.BetterExceptionWindow
    Public Class Main
        Inherits MBSubModuleBase
        Private Sub LoadBetterExceptionMCMUI()
            Dim bewUIDllFilePath = BewBinDir & "\BetterExceptionWindowConfigUI.dll"
            If Not File.Exists(bewUIDllFilePath) Then
                Print("Unable to load better exception window mcm ui. BetterExceptionWindowConfigUI.dll was not found. It's ok")
                Exit Sub
            End If
            Dim theDll = Assembly.LoadFrom(bewUIDllFilePath)
            Dim theSpecifiedModule = theDll.GetType("BetterExceptionWindowConfigUI.EntryPoint")
            Dim methodInf = theSpecifiedModule.GetMethod("Start")
            methodInf.Invoke(Nothing, New Object() {})
        End Sub
        Protected Overrides Sub OnBeforeInitialModuleScreenSetAsRoot()
            InstallLatePatches()
            InstallBreadcrumbs()
            If DisableBewButterlibException Or IsDebuggedByDnspy Then
                DisableButterlibFull()
            End If
            ControlPanelMcmSupport()
        End Sub
        Private Sub ControlPanelMcmSupport()
            Task.Delay(1000 * 2).ContinueWith(
                Sub()
                    If Not CheckIsAssemblyLoaded("Bannerlord.ButterLib.dll") Then
                        Exit Sub
                    End If
                    If IsMcmLoaded() Then
                        LoadBetterExceptionMCMUI()
                    End If
                End Sub)
        End Sub
        Private Sub DisableButterlibFull()
            If CheckIsAssemblyLoaded("Bannerlord.ButterLib.dll") Then
                DisableButterlibException()
            End If
        End Sub
        ''' <summary>
        ''' Fetches the latest solutions.json from the repo (master) so pushed definitions reach players on their next launch.
        ''' The local file is only replaced when the download is a valid, non-empty JSON array, so a bad push or a
        ''' truncated download never wipes the definitions the player already has.
        ''' </summary>
        Private Sub DownloadExceptionDefinitions()
            Dim url = DefinitionsDownloadUrl
            Dim target = BewExceptionDefinitionsPath
            Task.Delay(1000 * 1).ContinueWith(
                Sub()
                    Try
                        ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol Or SecurityProtocolType.Tls12
                        Console.WriteLine("Updating exception definitions")
                        Dim text As String
                        Using client As New WebClient
                            client.Encoding = Encoding.UTF8
                            client.Headers(HttpRequestHeader.CacheControl) = "no-cache"
                            text = client.DownloadString(New Uri(url))
                        End Using
                        Dim entries = JArray.Parse(text)
                        If entries.Count = 0 Then Throw New InvalidDataException("downloaded definitions are empty")
                        If File.Exists(target) AndAlso File.ReadAllText(target) = text Then
                            Console.WriteLine("Exception definitions are up to date")
                            Exit Sub
                        End If
                        Dim temp = target & ".download"
                        File.WriteAllText(temp, text, New UTF8Encoding(False))
                        If File.Exists(target) Then
                            File.Replace(temp, target, Nothing)
                        Else
                            File.Move(temp, target)
                        End If
                        Console.WriteLine("Exception definitions updated (" & entries.Count & " entries)")
                    Catch ex As Exception
                        Console.WriteLine("Failed to update exception definitions, keeping the local copy: " + ex.Message)
                    End Try
                End Sub)
        End Sub
        Private Shared pendingNotice As String ' set from a background thread, shown on the main thread

        ''' <summary>If dnSpy is installed and outdated (or is the archived original dnSpy), tell the player once.</summary>
        Private Sub CheckDnspyUpdateInBackground()
            If Not DnspyInstaller.IsInstalled() Then Exit Sub
            Task.Delay(1000 * 10).ContinueWith(
                Sub()
                    DnspyInstaller.GetLatestRelease()
                    Dim update = DnspyInstaller.GetUpdateDescription()
                    If update IsNot Nothing Then
                        pendingNotice = "dnSpy update available (" & update & "). Update it from Mod Options > Better Exception Window > Install / update dnSpy."
                    End If
                End Sub)
        End Sub

        Public Overrides Sub OnGameLoaded(game As Game, initializerObject As Object)
            SessionTaint.OnCampaignLoaded()
        End Sub

        Protected Overrides Sub OnApplicationTick(dt As Single)
            ExceptionContext.RegisterMainThread()
            Dim notice = Interlocked.Exchange(pendingNotice, Nothing)
            If notice IsNot Nothing Then Print(notice, False)
            CrashTests.TickCrashTests()
        End Sub

        Protected Overrides Sub OnSubModuleLoad()
            ' BEW handles crashes itself; the watchdog would steal them and block debugger attach.
            DisableWatchdogAndReport()
            ReadConfig()
            StartLogCapture()
            If EnableStdoutConsole Then SpawnConsole() Else StartLogger()
            DownloadExceptionDefinitions()
            CheckDnspyUpdateInBackground()
            If IsDebuggedByDnspy Then
                ' Restarted for debugging: install nothing, so exceptions reach dnSpy instead of the BEW window.
                Console.WriteLine("BetterExceptionWindow: started with --disablebew, exception handlers are off so the debugger gets the exceptions")
            ElseIf Debugger.IsAttached AndAlso Not AllowInDebugger Then
                Console.WriteLine("BetterExceptionWindow: debugger attached and AllowInDebugger is off, exception handlers are off")
            Else
                InitPatch()
            End If
        End Sub
    End Class
End Namespace
