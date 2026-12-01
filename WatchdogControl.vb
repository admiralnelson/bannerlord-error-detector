Imports System.Runtime.InteropServices
Imports System.Threading
Imports TaleWorlds.Engine
Imports TaleWorlds.Library

''' <summary>
''' Controls Bannerlord's crash watchdog (bin\Win64_Shipping_Client\Watchdog\Watchdog.exe).
'''
''' The watchdog attaches to the game as a *native debugger* (Watchdog.exe -p &lt;pid&gt;). While it is attached:
'''   * it grabs crashes before BEW can show its window, and
'''   * no other debugger (dnSpy) can attach, because a process can only have one native debugger.
'''
''' It can be started from two places, both honour the "/no_watchdog" command-line switch:
'''   * the launcher  (TaleWorlds.MountAndBlade.Launcher.Library.Program.Main -> New TaleWorlds.Library.Watchdog)
'''   * the engine    (TaleWorlds.Native.dll, args are forwarded via TaleWorlds.Starter.Library -> WotsMainDotNet)
''' </summary>
Public Module WatchdogControl
    ''' <summary>Launch switch that stops both the launcher and the engine from starting the watchdog.</summary>
    Public Const NoWatchdogArg As String = "/no_watchdog"

    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function CheckRemoteDebuggerPresent(hProcess As IntPtr, <MarshalAs(UnmanagedType.Bool)> ByRef isDebuggerPresent As Boolean) As <MarshalAs(UnmanagedType.Bool)> Boolean
    End Function

    <DllImport("kernel32.dll")>
    Private Function GetCurrentProcess() As IntPtr
    End Function

    ''' <summary>
    ''' True when a native debugger is attached to this process. Managed-only debuggers (dnSpy, VS managed)
    ''' don't set the debug port, so in practice this means the watchdog (or a native debugger like x64dbg).
    ''' </summary>
    Public Function IsNativeDebuggerAttached() As Boolean
        Dim present As Boolean
        Try
            If Not CheckRemoteDebuggerPresent(GetCurrentProcess(), present) Then Return False
        Catch
            Return False
        End Try
        Return present
    End Function

    ''' <summary>
    ''' Asks the watchdog to detach from the game and exit. Never kills Watchdog.exe directly:
    ''' killing an attached debugger would take the game down with it.
    ''' </summary>
    Public Sub DisableWatchdog()
        Try
            ' Watchdog started by the native engine.
            Utilities.DetachWatchdog()
        Catch ex As Exception
            Console.WriteLine("BetterExceptionWindow: engine DetachWatchdog failed: " & ex.Message)
        End Try
        Try
            ' Watchdog started by the launcher (sends "#TW#-dt1" through Debugger.Log; no-op when nothing listens).
            Watchdog.DetachAndClose()
        Catch ex As Exception
            Console.WriteLine("BetterExceptionWindow: launcher Watchdog.DetachAndClose failed: " & ex.Message)
        End Try
    End Sub

    ''' <summary>Waits until no native debugger (watchdog) is attached. Returns False on timeout.</summary>
    Public Function WaitForWatchdogDetached(timeoutMs As Integer) As Boolean
        Dim sw = Stopwatch.StartNew()
        While IsNativeDebuggerAttached()
            If sw.ElapsedMilliseconds >= timeoutMs Then Return False
            Thread.Sleep(100)
        End While
        Return True
    End Function

    ''' <summary>Disables the watchdog and reports the result on the console without blocking the caller.</summary>
    Public Sub DisableWatchdogAndReport()
        DisableWatchdog()
        Task.Run(
            Sub()
                If WaitForWatchdogDetached(5000) Then
                    Console.WriteLine("BetterExceptionWindow: Bannerlord watchdog is disabled")
                Else
                    Console.WriteLine("BetterExceptionWindow: a native debugger is still attached (watchdog did not detach)")
                End If
            End Sub)
    End Sub
End Module
