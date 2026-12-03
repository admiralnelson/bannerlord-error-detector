Imports System.Diagnostics
Imports System.IO
Imports System.Text
Imports Newtonsoft.Json

''' <summary>
''' job.txt written by tools/Invoke-BewTest.ps1: one key=value per line (result_file, done_file, tests, ...). Its path
''' comes from the BEW_TEST_JOB environment variable; without it the module stays idle.
''' </summary>
Public NotInheritable Class Job
    Public Const EnvVar As String = "BEW_TEST_JOB"
    Public ReadOnly Path As String
    Private ReadOnly values As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)

    Private Sub New(jobFile As String)
        Path = jobFile
        For Each line In IO.File.ReadAllLines(jobFile)
            Dim i = line.IndexOf("="c)
            If i > 0 Then values(line.Substring(0, i).Trim()) = line.Substring(i + 1).Trim()
        Next
    End Sub

    Public Shared Function FromEnvironment() As Job
        Dim file = Environment.GetEnvironmentVariable(EnvVar)
        If String.IsNullOrWhiteSpace(file) OrElse Not IO.File.Exists(file) Then Return Nothing
        Return New Job(file)
    End Function

    Public Function [Get](key As String, Optional fallback As String = "") As String
        Dim value As String = Nothing
        Return If(values.TryGetValue(key, value), value, fallback)
    End Function

    Public ReadOnly Property ResultFile As String
        Get
            Return [Get]("result_file")
        End Get
    End Property

    Public ReadOnly Property DoneFile As String
        Get
            Return [Get]("done_file")
        End Get
    End Property

    ''' <summary>The tests to run (comma separated); empty = all.</summary>
    Public Function Wants(test As String) As Boolean
        Dim list = [Get]("tests")
        If list = "" Then Return True
        Return list.Split(","c).Any(Function(t) t.Trim().Equals(test, StringComparison.OrdinalIgnoreCase))
    End Function
End Class

''' <summary>results.jsonl: one JSON object per line ("event": loaded, stage, pass, fail, info, summary), also in rgl_log.</summary>
Public NotInheritable Class ResultWriter
    Public Const LogPrefix As String = "[BewTests]"
    Private ReadOnly file As String
    Private ReadOnly clock As Stopwatch
    Public Passed As Integer
    Public Failed As Integer

    Public Sub New(file As String, clock As Stopwatch)
        Me.file = file
        Me.clock = clock
    End Sub

    Public Sub Write(kind As String, ParamArray fields As Object())
        Dim data As New Dictionary(Of String, Object) From {{"t", Math.Round(clock.Elapsed.TotalSeconds, 2)}, {"event", kind}}
        For i = 0 To fields.Length - 2 Step 2
            data(CStr(fields(i))) = fields(i + 1)
        Next
        If kind = "pass" Then Passed += 1
        If kind = "fail" Then Failed += 1
        Dim line = JsonConvert.SerializeObject(data)
        TaleWorlds.Library.Debug.Print(LogPrefix & " " & line)
        Try
            IO.File.AppendAllText(file, line & Environment.NewLine, New UTF8Encoding(False))
        Catch
        End Try
    End Sub

    Public Sub Check(test As String, name As String, ok As Boolean, detail As String)
        Write(If(ok, "pass", "fail"), "test", test, "check", name, "detail", detail)
    End Sub

    Public Shared Sub WriteDone(file As String, passed As Boolean)
        Try
            IO.File.WriteAllText(file, If(passed, "PASS", "FAIL"), New UTF8Encoding(False))
        Catch
        End Try
    End Sub
End Class

Public Enum StepState
    [Continue]
    Done
    Failed
End Enum

''' <summary>What one tick of a step returns; Wait = continue, but not before that many seconds.</summary>
Public NotInheritable Class StepResult
    Public State As StepState
    Public Message As String = ""
    Public WaitSeconds As Double

    Public Shared ReadOnly [Continue] As New StepResult With {.State = StepState.Continue}
    Public Shared ReadOnly Done As New StepResult With {.State = StepState.Done}

    Public Shared Function Fail(message As String) As StepResult
        Return New StepResult With {.State = StepState.Failed, .Message = message}
    End Function

    Public Shared Function Wait(seconds As Double) As StepResult
        Return New StepResult With {.State = StepState.Continue, .WaitSeconds = seconds}
    End Function
End Class

''' <summary>One step of the run, ticked from OnApplicationTick until it is done, fails or times out.</summary>
Public NotInheritable Class [Step]
    Public ReadOnly Name As String
    Public ReadOnly Tick As Func(Of StepResult)
    Public ReadOnly TimeoutSeconds As Double

    Public Sub New(name As String, tick As Func(Of StepResult), Optional timeoutSeconds As Double = 120)
        Me.Name = name
        Me.Tick = tick
        Me.TimeoutSeconds = timeoutSeconds
    End Sub

    ''' <summary>A step that runs once.</summary>
    Public Shared Function Once(name As String, action As Action) As [Step]
        Return New [Step](name, Function()
                                   action()
                                   Return StepResult.Done
                               End Function)
    End Function

    ''' <summary>A step that only waits.</summary>
    Public Shared Function Pause(name As String, seconds As Double) As [Step]
        Dim waited = False
        Return New [Step](name, Function()
                                   If waited Then Return StepResult.Done
                                   waited = True
                                   Return StepResult.Wait(seconds)
                               End Function, seconds + 30)
    End Function
End Class
