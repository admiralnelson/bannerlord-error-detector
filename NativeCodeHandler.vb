Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Text

Public Class NativeCodeHandler
    Private Delegate Function VectoredHandler(pExceptionInfo As IntPtr) As Integer
    Private Declare Function AddVectoredExceptionHandler Lib "kernel32.dll" (ByVal First As UInteger, ByVal Handler As VectoredHandler) As IntPtr
    Private Declare Function RemoveVectoredExceptionHandler Lib "kernel32.dll" (ByVal Handler As IntPtr) As UInteger
    Private Const EXCEPTION_ACCESS_VIOLATION As UInteger = &HC0000005UI
    ''' <summary>The same code as a signed DWORD, as Marshal.ReadInt32 returns it.</summary>
    Private Const ACCESS_VIOLATION_CODE As Integer = &HC0000005
    ' A vectored handler may only return these two. (EXCEPTION_EXECUTE_HANDLER = 1 is for SEH filters;
    ' Windows treats anything but CONTINUE_EXECUTION as CONTINUE_SEARCH.)
    Private Const EXCEPTION_CONTINUE_SEARCH As Integer = 0
    Private Const EXCEPTION_CONTINUE_EXECUTION As Integer = -1
    Private Const REDIRECT = &HF00000FDUI

    Private Shared singleton As NativeCodeHandler = Nothing
    Private handlerDelegate As VectoredHandler

    ' Define the EXCEPTION_RECORD structure
    <StructLayout(LayoutKind.Sequential)>
    Public Structure EXCEPTION_RECORD
        Public ExceptionCode As UInteger
        Public ExceptionFlags As UInteger
        Public ExceptionRecord As IntPtr
        Public ExceptionAddress As IntPtr
        Public NumberParameters As UInteger
        ' ULONG_PTR[15]: 8 bytes each on x64. For an access violation, [0] = 0 read / 1 write / 8 DEP,
        ' [1] = the inaccessible address.
        <MarshalAs(UnmanagedType.ByValArray, SizeConst:=15)>
        Public ExceptionInformation As ULong()
    End Structure

    ' Define the EXCEPTION_POINTERS structure
    <StructLayout(LayoutKind.Sequential)>
    Public Structure EXCEPTION_POINTERS
        Public ExceptionRecord As IntPtr
        Public ContextRecord As IntPtr
    End Structure

    Public Shared Function Install()
        If IsNothing(singleton) Then singleton = New NativeCodeHandler()
        Return singleton
    End Function

    Private Sub New()
        InstallVectoredExceptionHandler()
        DisableWatchdog()
        WriteGracefulHandlerIntoGameLauncher()
    End Sub

    Private Function BewVectoredHandler(ptrExceptionInfo As IntPtr) As Integer
        ' This runs for every first-chance exception in the process, including each managed throw and each
        ' managed NullReferenceException (the CLR raises those as access violations). Without the prompt there is
        ' nothing to do, so return before touching anything.
        If Not ShowHardCrashPrompt Then Return EXCEPTION_CONTINUE_SEARCH
        ' EXCEPTION_POINTERS.ExceptionRecord -> EXCEPTION_RECORD.ExceptionCode, read without allocating.
        Dim recordPtr = Marshal.ReadIntPtr(ptrExceptionInfo)
        If Marshal.ReadInt32(recordPtr) <> ACCESS_VIOLATION_CODE Then
            Return EXCEPTION_CONTINUE_SEARCH
        End If
        ' EXCEPTION_RECORD.ExceptionAddress (offset 16 on x64): managed NREs fault in JIT code or the runtime.
        If Not IsNativeFault(Marshal.ReadIntPtr(recordPtr, 16)) Then Return EXCEPTION_CONTINUE_SEARCH
        ' Capture a snapshot of the current call stack
        Dim traceString = ""
        Dim trace As New StackTrace(True)
        For Each frame As StackFrame In If(trace.GetFrames(), {})
            traceString = traceString & If(frame.GetMethod()?.Name, "?") & vbNewLine ' no method for some generated frames
        Next
        If ShowHardCrashPrompt Then
            Dim result As MsgBoxResult = MsgBox("A critical has occurred from the game engine. Do you want to retry?" & vbNewLine &
                                            "Traceback:" & vbNewLine &
                                            traceString & vbNewLine &
                                            "Abort = Close the program" & vbNewLine &
                                            "Retry = Opens exception window" & vbNewLine &
                                            "Ignore = Crash the program anyway", MsgBoxStyle.AbortRetryIgnore, "Error")
            Select Case result
                Case MsgBoxResult.Abort
                    KillGame()
                    Return EXCEPTION_CONTINUE_SEARCH
                Case MsgBoxResult.Retry
                    'exceptionRecord.ExceptionCode = REDIRECT
                    'Marshal.StructureToPtr(exceptionRecord, ptrExceptionInfo, False)
                    Return EXCEPTION_CONTINUE_SEARCH
                Case MsgBoxResult.Ignore
                    Return EXCEPTION_CONTINUE_SEARCH
            End Select
            Return EXCEPTION_CONTINUE_SEARCH
        Else
            Return EXCEPTION_CONTINUE_SEARCH
        End If
    End Function

    Private Const GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS As UInteger = &H4UI
    Private Const GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT As UInteger = &H2UI

    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Shared Function GetModuleHandleExW(dwFlags As UInteger, lpModuleName As IntPtr, ByRef phModule As IntPtr) As <MarshalAs(UnmanagedType.Bool)> Boolean
    End Function

    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
    Private Shared Function GetModuleFileNameW(hModule As IntPtr, lpFilename As StringBuilder, nSize As UInteger) As UInteger
    End Function

    ''' <summary>
    ''' True when the faulting instruction is inside a native module (TaleWorlds.Native.dll, a driver, ...).
    ''' False for JIT-compiled code (belongs to no module), the CLR itself and NGen images (*.ni.dll):
    ''' those access violations are turned into managed NullReferenceExceptions by the runtime.
    ''' </summary>
    Private Shared Function IsNativeFault(address As IntPtr) As Boolean
        Dim hModule As IntPtr
        If Not GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS Or GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, address, hModule) Then
            Return False
        End If
        Dim name As New StringBuilder(260)
        If GetModuleFileNameW(hModule, name, CUInt(name.Capacity)) = 0 Then Return True
        Dim file = Path.GetFileName(name.ToString()).ToLowerInvariant()
        Return Not (file = "clr.dll" OrElse file = "clrjit.dll" OrElse file.EndsWith(".ni.dll"))
    End Function

    Private Sub WriteGracefulHandlerIntoGameLauncher()
        Dim config = "<?xml version=""1.0"" encoding=""utf-8"" ?>
<configuration>
  <runtime>
    <legacyCorruptedStateExceptionsPolicy enabled=""True""/>
  </runtime>
</configuration>"
        Dim fileToWrite = BaseDir & "\TaleWorlds.MountAndBlade.Launcher.exe.config"
        fileToWrite = Path.GetFullPath(fileToWrite)
        FileIO.FileSystem.WriteAllText(fileToWrite, config, False)

    End Sub

    Private Sub InstallVectoredExceptionHandler()
        GC.KeepAlive(Me)
        handlerDelegate = AddressOf BewVectoredHandler
        GC.KeepAlive(handlerDelegate)
        Dim result = AddVectoredExceptionHandler(0, handlerDelegate)
        If result = IntPtr.Zero Then
            Print("failed to install exception handler")
        End If
    End Sub
End Class
