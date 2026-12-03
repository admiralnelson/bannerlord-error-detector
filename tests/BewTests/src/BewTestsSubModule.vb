Imports System.Diagnostics
Imports TaleWorlds.MountAndBlade

''' <summary>
''' In-game test harness for BEW (tests/README.md), after WarbandDateTime's. Does nothing unless BEW_TEST_JOB names a
''' job.txt. With a job it waits for the main menu, runs the selected tests one step per tick, writes JSON lines and a
''' done marker, and quits the game. A test that crashes the game leaves no done marker: the runner script reports it.
''' </summary>
Public NotInheritable Class BewTestsSubModule
    Inherits MBSubModuleBase

    Private ReadOnly clock As New Stopwatch()
    Private job As Job
    Private writer As ResultWriter
    Private ReadOnly steps As New Queue(Of [Step])
    Private current As [Step]
    Private currentStarted As Double
    Private nextTickAt As Double
    Private started As Boolean
    Private finished As Boolean

    Protected Overrides Sub OnSubModuleLoad()
        MyBase.OnSubModuleLoad()
        Try
            job = Job.FromEnvironment()
            If job Is Nothing Then
                TaleWorlds.Library.Debug.Print(ResultWriter.LogPrefix & " loaded, " & Job.EnvVar & " not set: idle")
                Exit Sub
            End If
            clock.Start()
            writer = New ResultWriter(job.ResultFile, clock)
            writer.Write("loaded", "job", job.Path, "tests", job.Get("tests", "(all)"))
        Catch ex As Exception
            TaleWorlds.Library.Debug.Print(ResultWriter.LogPrefix & " job load failed: " & ex.ToString())
            job = Nothing
        End Try
    End Sub

    ''' <summary>Fires when the main menu becomes root: the game data is loaded by then. The tests start here once.</summary>
    Public Overrides Sub OnInitialState()
        MyBase.OnInitialState()
        If job Is Nothing OrElse started Then Exit Sub
        started = True
        Try
            BannerlordConfig.StopGameOnFocusLost = False ' in memory only; never saved
            writer.Write("stage", "name", "main_menu")
            steps.Enqueue([Step].Pause("settle_at_menu", 2))
            If job.Wants("engine_caches") Then steps.Enqueue([Step].Once("engine_caches", Sub() EngineCachesTest.Run(writer)))
            If job.Wants("facegen_voice") Then
                For Each s In FaceGenVoiceTest.Steps(writer)
                    steps.Enqueue(s)
                Next
            End If
        Catch ex As Exception
            writer.Write("fail", "test", "(setup)", "detail", ex.ToString())
        End Try
    End Sub

    Protected Overrides Sub OnApplicationTick(dt As Single)
        MyBase.OnApplicationTick(dt)
        If job Is Nothing OrElse Not started OrElse finished Then Exit Sub
        ' Nothing may leave OnApplicationTick: it returns to native code.
        Try
            Dim now = clock.Elapsed.TotalSeconds
            If now < nextTickAt Then Exit Sub
            If current Is Nothing Then
                If steps.Count = 0 Then
                    Finish()
                    Exit Sub
                End If
                current = steps.Dequeue()
                currentStarted = now
                writer.Write("stage", "name", "step:" & current.Name)
            End If
            If now - currentStarted > current.TimeoutSeconds Then
                writer.Write("fail", "test", "(runner)", "check", current.Name, "detail", "timeout after " & current.TimeoutSeconds & " s")
                Finish()
                Exit Sub
            End If
            Dim result As StepResult
            Try
                result = current.Tick()
            Catch ex As Exception
                result = StepResult.Fail(ex.ToString())
            End Try
            Select Case result.State
                Case StepState.Done
                    current = Nothing
                Case StepState.Failed
                    writer.Write("fail", "test", "(step)", "check", current.Name, "detail", result.Message)
                    Finish()
                Case Else
                    If result.WaitSeconds > 0 Then nextTickAt = now + result.WaitSeconds
            End Select
        Catch ex As Exception
            TaleWorlds.Library.Debug.Print(ResultWriter.LogPrefix & " runner fault: " & ex.ToString())
            Finish()
        End Try
    End Sub

    Private Sub Finish()
        If finished Then Exit Sub
        finished = True
        Dim passed = writer.Failed = 0 AndAlso writer.Passed > 0
        writer.Write("summary", "passed", writer.Passed, "failed", writer.Failed, "verdict", If(passed, "PASS", "FAIL"))
        ResultWriter.WriteDone(job.DoneFile, passed)
        Try
            TaleWorlds.Engine.Utilities.QuitGame()
        Catch ex As Exception
            TaleWorlds.Library.Debug.Print(ResultWriter.LogPrefix & " quit failed: " & ex.Message)
        End Try
    End Sub
End Class
