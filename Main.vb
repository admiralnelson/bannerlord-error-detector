Imports System.ComponentModel
Imports System.IO
Imports System.Net
Imports System.Reflection
Imports System.Threading
Imports System.Windows.Forms
Imports HarmonyLib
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
        Private Sub DownloadExceptionDefinitions()
            Dim client As New WebClient
            Dim url = DefinitionsDownloadUrl
            Dim file = BewExceptionDefinitionsPath
            ServicePointManager.Expect100Continue = True
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls Or
                SecurityProtocolType.Tls11 Or
                SecurityProtocolType.Tls12 Or
                SecurityProtocolType.Ssl3

            Task.Delay(1000 * 1).ContinueWith(
                Sub()
                    Try
                        Console.WriteLine("Updating exception definitions")
                        client.DownloadFile(New Uri(url), file)
                    Catch ex As Exception
                        Console.WriteLine("Failed to update exception definitons due to this error " + ex.Message)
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

        Protected Overrides Sub OnApplicationTick(dt As Single)
            Dim notice = Interlocked.Exchange(pendingNotice, Nothing)
            If notice IsNot Nothing Then Print(notice, False)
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
