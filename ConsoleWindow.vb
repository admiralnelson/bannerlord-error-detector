Imports System.IO
Imports System.Text

Public Module ConsoleWindow
    Dim consoleSpawned = False
    Dim loggerStarted = False
    Declare Function AllocConsole Lib "kernel32.dll" () As Boolean
    Declare Function GetStdHandle Lib "kernel32.dll" (nStdHandle As Integer) As IntPtr
    Declare Function SetStdHandle Lib "kernel32.dll" (nStdHandle As Integer, hHandle As IntPtr) As Boolean

    Dim consoleCopyInstance
    Public Sub StartLogger()
        If loggerStarted Then Exit Sub
        Exit Sub
        'FIX ME!
        Dim filename = String.Format("text-{0:yyyy-MM-dd_hh-mm-ss-tt}.log", DateTime.Now)
        Directory.CreateDirectory(BewBasePath & "\logs\")
        Dim logPath = BewBasePath & "\logs\" & filename
        consoleCopyInstance = New ConsoleCopy(logPath)
    End Sub
    Public Sub SpawnConsole()
        If consoleSpawned Then Exit Sub
        AllocConsole()
        Dim writer As New StreamWriter(Console.OpenStandardOutput())
        writer.AutoFlush = True
        Console.SetOut(writer)

        Console.Title = "Bannerlord stdout/stdin console. Do not close this window!"

        Trace.Listeners.Clear()

        ' Wrap (not replace) the game's debug manager so rgl_log keeps receiving managed logs.
        InstallManagedTee()
        ' The console always shows the engine log (rgl_log) live, whether or not StreamGameLog is on.
        If IsEngineStreamActive Then
            ' Already capturing: replay what was logged before the console existed.
            For Each line In GetEngineLog().Split({vbCrLf, vbLf}, StringSplitOptions.None)
                WriteCapturedLine("engine", line, TaleWorlds.Library.Debug.DebugColor.White)
            Next
            AddHandler LineCaptured, AddressOf WriteCapturedLine
        Else
            AddHandler LineCaptured, AddressOf WriteCapturedLine
            Try
                EngineLogHook.Install() ' seeds from rgl_log on disk, so the history is printed too
            Catch ex As Exception
                Console.WriteLine("BetterExceptionWindow: engine log stream unavailable: " & ex.Message)
            End Try
        End If
        loggerStarted = True
        consoleSpawned = True
    End Sub

    Private ReadOnly consoleLock As New Object()
    Private ReadOnly ColorMap As New Dictionary(Of TaleWorlds.Library.Debug.DebugColor, ConsoleColor) From {
        {TaleWorlds.Library.Debug.DebugColor.White, ConsoleColor.White},
        {TaleWorlds.Library.Debug.DebugColor.Red, ConsoleColor.Red},
        {TaleWorlds.Library.Debug.DebugColor.Blue, ConsoleColor.Blue},
        {TaleWorlds.Library.Debug.DebugColor.Green, ConsoleColor.Green},
        {TaleWorlds.Library.Debug.DebugColor.Yellow, ConsoleColor.Yellow},
        {TaleWorlds.Library.Debug.DebugColor.Cyan, ConsoleColor.Cyan},
        {TaleWorlds.Library.Debug.DebugColor.Magenta, ConsoleColor.Magenta},
        {TaleWorlds.Library.Debug.DebugColor.Purple, ConsoleColor.Magenta},
        {TaleWorlds.Library.Debug.DebugColor.BrightWhite, ConsoleColor.White},
        {TaleWorlds.Library.Debug.DebugColor.DarkRed, ConsoleColor.DarkRed},
        {TaleWorlds.Library.Debug.DebugColor.DarkBlue, ConsoleColor.DarkBlue},
        {TaleWorlds.Library.Debug.DebugColor.DarkGreen, ConsoleColor.DarkGreen},
        {TaleWorlds.Library.Debug.DebugColor.DarkCyan, ConsoleColor.DarkCyan},
        {TaleWorlds.Library.Debug.DebugColor.DarkYellow, ConsoleColor.DarkYellow}
    }

    ''' <summary>
    ''' Engine stream active: show the engine lines (managed logs already flow through it), plus managed lines
    ''' tagged [managed] when verbose capture is on. Engine stream off: show managed lines as before.
    ''' </summary>
    Private Sub WriteCapturedLine(channel As String, line As String, color As TaleWorlds.Library.Debug.DebugColor)
        Dim engineActive = IsEngineStreamActive
        Dim text = line
        Dim fg As ConsoleColor
        If channel = "engine" Then
            fg = If(line.Contains("ERROR"), ConsoleColor.Red, If(line.Contains("WARNING"), ConsoleColor.Yellow, ConsoleColor.Gray))
        Else
            If engineActive AndAlso Not CaptureVerboseLog Then Exit Sub
            If engineActive Then text = "[managed] " & line : fg = ConsoleColor.DarkGray
            If Not engineActive Then fg = If(ColorMap.ContainsKey(color), ColorMap(color), ConsoleColor.White)
        End If
        SyncLock consoleLock
            Console.ForegroundColor = fg
            Console.WriteLine(text)
            Console.ResetColor()
        End SyncLock
    End Sub
End Module

Class ConsoleCopy
    Implements IDisposable

    Private fileStream As FileStream
    Private fileWriter As StreamWriter
    Private doubleWriterz As TextWriter
    Private oldOut As TextWriter

    Class DoubleWriter
        Inherits TextWriter

        Private one As TextWriter
        Private two As TextWriter

        Public Sub New(ByVal one As TextWriter, ByVal two As TextWriter)
            Me.one = one
            Me.two = two
        End Sub

        Public Overrides ReadOnly Property Encoding As Encoding
            Get
                Return one.Encoding
            End Get
        End Property

        Public Overrides Sub Flush()
            one.Flush()
            two.Flush()
        End Sub

        Public Overrides Sub Write(ByVal value As Char)
            one.Write(value)
            two.Write(value)
        End Sub
    End Class

    Public Sub New(ByVal path As String)
        oldOut = Console.Out

        Try
            fileStream = File.Create(path)
            fileWriter = New StreamWriter(fileStream)
            fileWriter.AutoFlush = True
            doubleWriterz = New DoubleWriter(fileWriter, oldOut)
        Catch e As Exception
            Console.WriteLine("Cannot open file for writing")
            Console.WriteLine(e.Message)
            Return
        End Try

        Console.SetOut(doubleWriterz)
    End Sub

    Public Sub Dispose()
        Console.SetOut(oldOut)

        If fileWriter IsNot Nothing Then
            fileWriter.Flush()
            fileWriter.Close()
            fileWriter = Nothing
        End If

        If fileStream IsNot Nothing Then
            fileStream.Close()
            fileStream = Nothing
        End If
    End Sub

    Private Sub IDisposable_Dispose() Implements IDisposable.Dispose
        Dispose()
    End Sub
End Class

