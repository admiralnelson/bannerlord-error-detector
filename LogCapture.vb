Imports System.Collections.Concurrent
Imports System.ComponentModel
Imports System.IO
Imports System.Runtime.CompilerServices
Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Threading
Imports TaleWorlds.Library

''' <summary>
''' Live capture of the game's logs, instead of re-reading rgl_log_*.txt from disk when a crash happens.
'''
''' Engine stream (StreamGameLog):
'''   The native engine (TaleWorlds.Native.dll) writes rgl_log_&lt;pid&gt;.txt with CRT fputs/fwrite, which end in WriteFile
'''   inside ucrtbase.dll. We patch the WriteFile import slot of the engine and of ucrtbase, forward every call to the real WriteFile,
'''   and copy the bytes that go to the rgl_log file. This is exactly the file content, in real time,
'''   for this process only. Messages below the engine's log_level are dropped by the engine before they
'''   reach any sink, so they cannot be captured here.
'''
''' Managed stream (CaptureVerboseLog):
'''   Wraps TaleWorlds.Library.Debug.DebugManager. Every Debug.Print / PrintWarning / PrintError / assert from
'''   managed code (game + mods) is recorded at every log level, including the ones the engine filters out,
'''   then forwarded unchanged to the game's own debug manager so rgl_log keeps working.
''' </summary>
Public Module LogCapture
    Private Const MaxLines As Integer = 20000

    Private ReadOnly engineLines As New LineBuffer(MaxLines)
    Private ReadOnly managedLines As New LineBuffer(MaxLines)

    ''' <summary>Raised on a background thread for every captured line. channel = "engine" or "managed".</summary>
    Public Event LineCaptured(channel As String, line As String, color As Debug.DebugColor)

    Public ReadOnly Property IsEngineStreamActive As Boolean
        Get
            Return EngineLogHook.IsInstalled
        End Get
    End Property

    Public ReadOnly Property IsManagedStreamActive As Boolean
        Get
            Return TypeOf Debug.DebugManager Is TeeDebugManager
        End Get
    End Property

    ''' <summary>Starts the capture according to the config flags. Safe to call more than once.</summary>
    Public Sub StartLogCapture()
        If StreamGameLog Then
            Try
                EngineLogHook.Install()
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: engine log stream unavailable, falling back to rgl_log file: " & ex.Message)
            End Try
        End If
        If CaptureVerboseLog OrElse EnableStdoutConsole Then InstallManagedTee()
    End Sub

    ''' <summary>Wraps the current debug manager (once). Also used by the stdout console.</summary>
    Public Sub InstallManagedTee()
        Dim current = Debug.DebugManager
        If TypeOf current Is TeeDebugManager Then Exit Sub
        Debug.DebugManager = New TeeDebugManager(current)
    End Sub

    Public Function GetEngineLog() As String
        Return engineLines.GetText()
    End Function

    Public Function GetManagedLog() As String
        Return managedLines.GetText()
    End Function

    Friend Sub OnEngineText(text As String)
        For Each line In engineLines.AppendText(text)
            RaiseEvent LineCaptured("engine", line, Debug.DebugColor.White)
        Next
    End Sub

    Friend Sub OnManagedLine(line As String, color As Debug.DebugColor)
        If CaptureVerboseLog Then managedLines.AppendLine(line)
        RaiseEvent LineCaptured("managed", line, color)
    End Sub

    ''' <summary>Thread-safe ring buffer of lines; keeps an unfinished last line until its newline arrives.</summary>
    Private Class LineBuffer
        Private ReadOnly lines As New Queue(Of String)
        Private ReadOnly max As Integer
        Private pendingLine As New StringBuilder()
        Private ReadOnly gate As New Object()

        Public Sub New(max As Integer)
            Me.max = max
        End Sub

        Public Sub AppendLine(line As String)
            SyncLock gate
                Push(line)
            End SyncLock
        End Sub

        ''' <summary>Appends raw text, returns the lines it completed.</summary>
        Public Function AppendText(text As String) As List(Of String)
            Dim done As New List(Of String)
            SyncLock gate
                For Each ch In text
                    If ch = vbLf Then
                        Dim line = pendingLine.ToString().TrimEnd(ChrW(13))
                        pendingLine.Clear()
                        Push(line)
                        done.Add(line)
                    Else
                        pendingLine.Append(ch)
                    End If
                Next
            End SyncLock
            Return done
        End Function

        Private Sub Push(line As String)
            lines.Enqueue(line)
            While lines.Count > max
                lines.Dequeue()
            End While
        End Sub

        Public Function GetText() As String
            SyncLock gate
                Dim sb As New StringBuilder()
                For Each l In lines
                    sb.AppendLine(l)
                Next
                If pendingLine.Length > 0 Then sb.Append(pendingLine.ToString())
                Return sb.ToString()
            End SyncLock
        End Function
    End Class
End Module

''' <summary>
''' Import-address-table hook of WriteFile inside TaleWorlds.Native.dll and ucrtbase.dll (see HookedModules).
''' Only calls made through those modules are affected; managed code (Console, FileStream) calls kernel32 directly.
''' </summary>
Friend Module EngineLogHook
    <UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError:=True)>
    Private Delegate Function WriteFileFn(hFile As IntPtr, lpBuffer As IntPtr, nNumberOfBytesToWrite As UInteger,
                                          lpNumberOfBytesWritten As IntPtr, lpOverlapped As IntPtr) As Integer

    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
    Private Function GetModuleHandleW(lpModuleName As String) As IntPtr
    End Function
    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function VirtualProtect(lpAddress As IntPtr, dwSize As UIntPtr, flNewProtect As UInteger, ByRef lpflOldProtect As UInteger) As <MarshalAs(UnmanagedType.Bool)> Boolean
    End Function
    <DllImport("kernel32.dll", CharSet:=CharSet.Unicode, SetLastError:=True)>
    Private Function GetFinalPathNameByHandleW(hFile As IntPtr, lpszFilePath As StringBuilder, cchFilePath As UInteger, dwFlags As UInteger) As UInteger
    End Function
    <DllImport("kernel32.dll")>
    Private Sub SetLastError(dwErrCode As Integer)
    End Sub

    <StructLayout(LayoutKind.Sequential)>
    Private Structure BY_HANDLE_FILE_INFORMATION
        Public dwFileAttributes As UInteger
        Public ftCreationTime As Long
        Public ftLastAccessTime As Long
        Public ftLastWriteTime As Long
        Public dwVolumeSerialNumber As UInteger
        Public nFileSizeHigh As UInteger
        Public nFileSizeLow As UInteger
        Public nNumberOfLinks As UInteger
        Public nFileIndexHigh As UInteger
        Public nFileIndexLow As UInteger
    End Structure

    <DllImport("kernel32.dll", SetLastError:=True)>
    Private Function GetFileInformationByHandle(hFile As IntPtr, ByRef info As BY_HANDLE_FILE_INFORMATION) As <MarshalAs(UnmanagedType.Bool)> Boolean
    End Function

    Private Const PAGE_READWRITE As UInteger = &H4
    Private ReadOnly RglLogName As New Regex("^rgl_log_\d+\.txt$", RegexOptions.IgnoreCase)

    <DllImport("kernel32.dll", CharSet:=CharSet.Ansi, SetLastError:=True, BestFitMapping:=False)>
    Private Function GetProcAddress(hModule As IntPtr, lpProcName As String) As IntPtr
    End Function

    ''' <summary>
    ''' Modules whose WriteFile import gets patched:
    '''  * TaleWorlds.Native.dll : the engine's direct WriteFile calls
    '''  * ucrtbase.dll          : the CRT. The engine writes rgl_log with fputs/fwrite/fflush
    '''                            (api-ms-win-crt-stdio -> ucrtbase), and ucrtbase is what finally calls WriteFile.
    ''' The CLR uses its own private CRT (ucrtbase_clr0400.dll), so managed code is never routed through the hook.
    ''' </summary>
    Private ReadOnly HookedModules As String() = {"TaleWorlds.Native.dll", "ucrtbase.dll"}

    Private ReadOnly patchedSlots As New List(Of KeyValuePair(Of IntPtr, IntPtr)) ' slot -> value before patching
    Private original As WriteFileFn
    Private hook As WriteFileFn ' kept alive for the lifetime of the process
    Private ReadOnly installLock As New Object()

    ' file identity (volume serial, file index) -> "is this an rgl_log file".
    ' Keyed by identity, not by handle value: Windows reuses handle values as soon as a file is closed.
    Private ReadOnly fileCache As New ConcurrentDictionary(Of Tuple(Of UInteger, ULong), Boolean)

    Private ReadOnly pending As New BlockingCollection(Of Byte())(New ConcurrentQueue(Of Byte()), 4096)
    Private consumer As Thread

    Public ReadOnly Property IsInstalled As Boolean
        Get
            SyncLock installLock
                Return patchedSlots.Count > 0
            End SyncLock
        End Get
    End Property

    Public Sub Install()
        Install(HookedModules, seedFile:=True)
    End Sub

    ''' <summary>Hooks WriteFile in the given modules. Parameterised only so the hook can be tested outside the game.</summary>
    Friend Sub Install(moduleNames As IEnumerable(Of String), seedFile As Boolean)
        SyncLock installLock
            If patchedSlots.Count > 0 Then Exit Sub

            ' Every patched slot calls the real kernel32!WriteFile, whichever DLL name the module imported it through.
            Dim realWriteFile = GetProcAddress(GetModuleHandleW("kernel32.dll"), "WriteFile")
            If realWriteFile = IntPtr.Zero Then Throw New InvalidOperationException("kernel32!WriteFile not found")
            original = CType(Marshal.GetDelegateForFunctionPointer(realWriteFile, GetType(WriteFileFn)), WriteFileFn)
            hook = AddressOf HookedWriteFile

            Dim slots As New List(Of IntPtr)
            Dim missing As New List(Of String)
            For Each name In moduleNames
                Dim moduleBase = GetModuleHandleW(name)
                Dim slot = If(moduleBase = IntPtr.Zero, IntPtr.Zero, FindImportSlot(moduleBase, "WriteFile"))
                If slot = IntPtr.Zero Then missing.Add(name) Else slots.Add(slot)
            Next
            If slots.Count = 0 Then Throw New InvalidOperationException("WriteFile import not found in " & String.Join(", ", missing))
            If missing.Count > 0 Then Console.WriteLine("BetterExceptionWindow: engine log stream: no WriteFile import in " & String.Join(", ", missing))

            If consumer Is Nothing Then
                consumer = New Thread(AddressOf ConsumeLoop) With {.IsBackground = True, .Name = "BEW engine log stream"}
                consumer.Start()
                AddHandler AppDomain.CurrentDomain.ProcessExit, Sub() Uninstall()
            End If

            ' The engine logged a lot before BEW was loaded; seed the buffer with what is already on disk.
            ' (A line written between this read and the patch below can be missed; there is no way to close that gap.)
            If seedFile Then SeedFromFile()
            Dim hookPtr = Marshal.GetFunctionPointerForDelegate(hook)
            For Each slot In slots
                patchedSlots.Add(New KeyValuePair(Of IntPtr, IntPtr)(slot, Marshal.ReadIntPtr(slot)))
                WriteSlot(slot, hookPtr)
            Next
        End SyncLock
    End Sub

    Public Sub Uninstall()
        SyncLock installLock
            For Each p In patchedSlots
                WriteSlot(p.Key, p.Value)
            Next
            patchedSlots.Clear()
        End SyncLock
    End Sub

    Private Sub WriteSlot(slot As IntPtr, value As IntPtr)
        Dim oldProtect As UInteger
        If Not VirtualProtect(slot, CType(IntPtr.Size, UIntPtr), PAGE_READWRITE, oldProtect) Then
            Throw New Win32Exception(Marshal.GetLastWin32Error())
        End If
        Marshal.WriteIntPtr(slot, value) ' aligned 8-byte store: atomic on x64, so engine threads see old or new, never torn
        VirtualProtect(slot, CType(IntPtr.Size, UIntPtr), oldProtect, oldProtect)
    End Sub

    ''' <summary>rgl_log_&lt;pid&gt;.txt of this process (the engine names the file after the game's PID).</summary>
    Public Function CurrentRglLogPath() As String
        Return Path.Combine(GetBanenrlordProgramDataPath(), "logs", "rgl_log_" & Process.GetCurrentProcess().Id & ".txt")
    End Function

    Private Sub SeedFromFile()
        Try
            Dim file = CurrentRglLogPath()
            If Not IO.File.Exists(file) Then Exit Sub
            Using fs As New FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite Or FileShare.Delete),
                  reader As New StreamReader(fs, Encoding.UTF8)
                OnEngineText(reader.ReadToEnd())
            End Using
        Catch ex As Exception
            Console.WriteLine("BetterExceptionWindow: could not read existing rgl_log: " & ex.Message)
        End Try
    End Sub

    Private Function HookedWriteFile(hFile As IntPtr, lpBuffer As IntPtr, nNumberOfBytesToWrite As UInteger,
                                     lpNumberOfBytesWritten As IntPtr, lpOverlapped As IntPtr) As Integer
        ' Copy first: with overlapped I/O the buffer must stay valid until completion anyway,
        ' but we never want to read it after handing it to the OS.
        Dim captured As Byte() = Nothing
        Try
            If nNumberOfBytesToWrite > 0 AndAlso lpBuffer <> IntPtr.Zero AndAlso IsRglLog(hFile) Then
                captured = New Byte(CInt(nNumberOfBytesToWrite) - 1) {}
                Marshal.Copy(lpBuffer, captured, 0, captured.Length)
            End If
        Catch
            captured = Nothing
        End Try

        Dim result = original(hFile, lpBuffer, nNumberOfBytesToWrite, lpNumberOfBytesWritten, lpOverlapped)
        Dim lastError = Marshal.GetLastWin32Error()

        If captured IsNot Nothing Then pending.TryAdd(captured) ' drop rather than block the engine when full
        SetLastError(lastError)
        Return result
    End Function

    Private Function IsRglLog(hFile As IntPtr) As Boolean
        ' One cheap syscall per write; fails for pipes/console handles, which are never the log.
        Dim info As BY_HANDLE_FILE_INFORMATION
        If Not GetFileInformationByHandle(hFile, info) Then Return False
        Dim id = Tuple.Create(info.dwVolumeSerialNumber, (CULng(info.nFileIndexHigh) << 32) Or info.nFileIndexLow)
        Dim isLog As Boolean
        If fileCache.TryGetValue(id, isLog) Then Return isLog

        isLog = False
        Dim sb As New StringBuilder(1024)
        Dim len = GetFinalPathNameByHandleW(hFile, sb, CUInt(sb.Capacity), 0)
        If len > 0 AndAlso len < sb.Capacity Then
            isLog = RglLogName.IsMatch(Path.GetFileName(sb.ToString()))
        End If
        fileCache(id) = isLog
        Return isLog
    End Function

    Private Sub ConsumeLoop()
        Dim decoder = Encoding.UTF8.GetDecoder()
        For Each chunk In pending.GetConsumingEnumerable()
            Try
                Dim chars(decoder.GetCharCount(chunk, 0, chunk.Length) - 1) As Char
                decoder.GetChars(chunk, 0, chunk.Length, chars, 0)
                OnEngineText(New String(chars))
            Catch ex As Exception
                ' never let the stream thread die
            End Try
        Next
    End Sub

    ''' <summary>
    ''' Returns the address of the IAT entry for functionName in the loaded module, whatever DLL it is imported from
    ''' (kernel32.dll, api-ms-win-core-file-l1-1-0.dll, ...).
    ''' </summary>
    Private Function FindImportSlot(moduleBase As IntPtr, functionName As String) As IntPtr
        Dim peOffset = Marshal.ReadInt32(moduleBase, &H3C)
        Dim optionalHeader = peOffset + 24
        If Marshal.ReadInt16(moduleBase, optionalHeader) <> &H20B Then Throw New NotSupportedException("not a PE32+ image")
        Dim importDirRva = Marshal.ReadInt32(moduleBase, optionalHeader + 112 + 8) ' DataDirectory[1]
        If importDirRva = 0 Then Return IntPtr.Zero

        Dim descriptor = importDirRva
        While True
            Dim originalFirstThunk = Marshal.ReadInt32(moduleBase, descriptor)
            Dim nameRva = Marshal.ReadInt32(moduleBase, descriptor + 12)
            Dim firstThunk = Marshal.ReadInt32(moduleBase, descriptor + 16)
            If nameRva = 0 Then Exit While
            ' Without an OriginalFirstThunk the names are gone once the loader has filled the IAT; skip.
            If originalFirstThunk <> 0 Then
                Dim i = 0
                While True
                    Dim thunk = Marshal.ReadInt64(moduleBase, originalFirstThunk + i * 8)
                    If thunk = 0 Then Exit While
                    If thunk > 0 Then ' high bit clear = import by name
                        Dim importName = Marshal.PtrToStringAnsi(moduleBase + CInt(thunk And &H7FFFFFFF) + 2)
                        If importName = functionName Then Return moduleBase + firstThunk + i * 8
                    End If
                    i += 1
                End While
            End If
            descriptor += 20
        End While
        Return IntPtr.Zero
    End Function
End Module

''' <summary>
''' Decorator around the game's IDebugManager: records every managed log call, then forwards it unchanged.
''' </summary>
Friend Class TeeDebugManager
    Implements IDebugManager

    Private ReadOnly inner As IDebugManager

    Public Sub New(inner As IDebugManager)
        Me.inner = inner
    End Sub

    Private Shared Sub Record(prefix As String, message As String, color As Debug.DebugColor)
        Try
            OnManagedLine("[" & DateTime.Now.ToString("HH:mm:ss.fff") & "] " & prefix & message, color)
        Catch
        End Try
    End Sub

    Public Sub Print(message As String, Optional logLevel As Integer = 0, Optional color As Debug.DebugColor = Debug.DebugColor.White, Optional debugFilter As ULong = 17592186044416) Implements IDebugManager.Print
        Record("[L" & logLevel & "] ", message, color)
        inner?.Print(message, logLevel, color, debugFilter)
    End Sub

    Public Sub PrintWarning(warning As String, Optional debugFilter As ULong = 17592186044416) Implements IDebugManager.PrintWarning
        Record("[WARN] ", warning, Debug.DebugColor.Yellow)
        inner?.PrintWarning(warning, debugFilter)
    End Sub

    Public Sub PrintError([error] As String, stackTrace As String, Optional debugFilter As ULong = 17592186044416) Implements IDebugManager.PrintError
        Record("[ERROR] ", [error] & If(String.IsNullOrEmpty(stackTrace), "", vbNewLine & stackTrace), Debug.DebugColor.Red)
        inner?.PrintError([error], stackTrace, debugFilter)
    End Sub

    Public Sub ShowWarning(message As String) Implements IDebugManager.ShowWarning
        Record("[WARN] ", message, Debug.DebugColor.Yellow)
        inner?.ShowWarning(message)
    End Sub

    Public Sub ShowError(message As String) Implements IDebugManager.ShowError
        Record("[ERROR] ", message, Debug.DebugColor.Red)
        inner?.ShowError(message)
    End Sub

    Public Sub Assert(condition As Boolean, message As String, <CallerFilePath> Optional callerFile As String = "", <CallerMemberName> Optional callerMethod As String = "", <CallerLineNumber> Optional callerLine As Integer = 0) Implements IDebugManager.Assert
        If Not condition Then Record("[ASSERT] ", message & " (" & callerFile & ":" & callerLine & " " & callerMethod & ")", Debug.DebugColor.Red)
        inner?.Assert(condition, message, callerFile, callerMethod, callerLine)
    End Sub

    Public Sub SilentAssert(condition As Boolean, Optional message As String = "", Optional getDump As Boolean = False, <CallerFilePath> Optional callerFile As String = "", <CallerMemberName> Optional callerMethod As String = "", <CallerLineNumber> Optional callerLine As Integer = 0) Implements IDebugManager.SilentAssert
        If Not condition Then Record("[SILENT ASSERT] ", message & " (" & callerFile & ":" & callerLine & " " & callerMethod & ")", Debug.DebugColor.Yellow)
        inner?.SilentAssert(condition, message, getDump, callerFile, callerMethod, callerLine)
    End Sub

    Public Sub DisplayDebugMessage(message As String) Implements IDebugManager.DisplayDebugMessage
        Record("[DEBUG] ", message, Debug.DebugColor.White)
        inner?.DisplayDebugMessage(message)
    End Sub

    Public Sub WatchVariable(name As String, value As Object) Implements IDebugManager.WatchVariable
        inner?.WatchVariable(name, value)
    End Sub

    Public Sub WriteDebugLineOnScreen(message As String) Implements IDebugManager.WriteDebugLineOnScreen
        inner?.WriteDebugLineOnScreen(message)
    End Sub

    Public Sub ShowMessageBox(lpText As String, lpCaption As String, uType As UInteger) Implements IDebugManager.ShowMessageBox
        Record("[MSGBOX] ", lpCaption & ": " & lpText, Debug.DebugColor.Yellow)
        inner?.ShowMessageBox(lpText, lpCaption, uType)
    End Sub

    Public Sub RenderDebugLine(position As Vec3, direction As Vec3, Optional color As UInteger = UInteger.MaxValue, Optional depthCheck As Boolean = False, Optional time As Single = 0) Implements IDebugManager.RenderDebugLine
        inner?.RenderDebugLine(position, direction, color, depthCheck, time)
    End Sub

    Public Sub RenderDebugSphere(position As Vec3, radius As Single, Optional color As UInteger = UInteger.MaxValue, Optional depthCheck As Boolean = False, Optional time As Single = 0) Implements IDebugManager.RenderDebugSphere
        inner?.RenderDebugSphere(position, radius, color, depthCheck, time)
    End Sub

    Public Sub RenderDebugText3D(position As Vec3, text As String, Optional color As UInteger = UInteger.MaxValue, Optional screenPosOffsetX As Integer = 0, Optional screenPosOffsetY As Integer = 0, Optional time As Single = 0) Implements IDebugManager.RenderDebugText3D
        inner?.RenderDebugText3D(position, text, color, screenPosOffsetX, screenPosOffsetY, time)
    End Sub

    Public Sub RenderDebugFrame(frame As MatrixFrame, lineLength As Single, Optional time As Single = 0) Implements IDebugManager.RenderDebugFrame
        inner?.RenderDebugFrame(frame, lineLength, time)
    End Sub

    Public Sub RenderDebugText(screenX As Single, screenY As Single, text As String, Optional color As UInteger = UInteger.MaxValue, Optional time As Single = 0) Implements IDebugManager.RenderDebugText
        inner?.RenderDebugText(screenX, screenY, text, color, time)
    End Sub

    Public Sub RenderDebugRectWithColor(left As Single, bottom As Single, right As Single, top As Single, Optional color As UInteger = UInteger.MaxValue) Implements IDebugManager.RenderDebugRectWithColor
        inner?.RenderDebugRectWithColor(left, bottom, right, top, color)
    End Sub

    Public Sub SetCrashReportCustomString(customString As String) Implements IDebugManager.SetCrashReportCustomString
        inner?.SetCrashReportCustomString(customString)
    End Sub

    Public Sub SetCrashReportCustomStack(customStack As String) Implements IDebugManager.SetCrashReportCustomStack
        inner?.SetCrashReportCustomStack(customStack)
    End Sub

    Public Sub SetTestModeEnabled(testModeEnabled As Boolean) Implements IDebugManager.SetTestModeEnabled
        inner?.SetTestModeEnabled(testModeEnabled)
    End Sub

    Public Sub AbortGame() Implements IDebugManager.AbortGame
        inner?.AbortGame()
    End Sub

    Public Sub DoDelayedexit(returnCode As Integer) Implements IDebugManager.DoDelayedexit
        inner?.DoDelayedexit(returnCode)
    End Sub

    Public Function GetDebugVector() As Vec3 Implements IDebugManager.GetDebugVector
        If inner Is Nothing Then Return New Vec3(0, 0, 0)
        Return inner.GetDebugVector()
    End Function

    Public Sub SetDebugVector(value As Vec3) Implements IDebugManager.SetDebugVector
        inner?.SetDebugVector(value)
    End Sub

    Public Sub ReportMemoryBookmark(message As String) Implements IDebugManager.ReportMemoryBookmark
        inner?.ReportMemoryBookmark(message)
    End Sub
End Class
