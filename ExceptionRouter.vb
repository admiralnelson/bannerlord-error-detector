Imports System.Reflection
Imports System.Windows.Forms

''' <summary>Where BEW caught an exception.</summary>
Public Enum CatchSite
    ApplicationTick
    ModuleTick
    ComponentBehaviourTick
    MissionScreenTick
    ScreenTick
    ScreenUpdate
    MissionTick
    MissionBehaviourTick
    SubModuleLoad
    NativeCallback
    Unhandled
End Enum

''' <summary>
''' Single entry point for every exception BEW catches (Harmony finalizers, native callback filter,
''' unhandled exception events).
''' </summary>
Public Module ExceptionRouter
    ''' <summary>
    ''' Shows the error window. Returns Nothing when the user chose to continue (the exception is swallowed),
    ''' otherwise the exception to rethrow.
    ''' </summary>
    ''' <param name="callback">The patched method, for <see cref="CatchSite.NativeCallback"/>.</param>
    Public Function Handle(ex As Exception, site As CatchSite, Optional callback As MethodBase = Nothing) As Exception
        If ex Is Nothing Then Return Nothing
        ' A swallowed exception makes a callback return default(T). For pointer results native code then
        ' receives a null pointer and crashes later without a managed stack, so continuing is not offered.
        Dim canContinue = Not (site = CatchSite.NativeCallback AndAlso ReturnsPointer(callback))
        Dim hash = GetExceptionHash(ex)
        Dim count = 1
        SyncLock occurrences
            If occurrences.TryGetValue(hash, count) Then count += 1 Else count = 1
            occurrences(hash) = count
            If canContinue AndAlso suppressed.Contains(hash) Then
                LogSuppressed(ex, count)
                SessionTaint.Mark(ex, hash)
                Return Nothing
            End If
        End SyncLock
        Dim window As New ErrorWindow
        ErrorWindow.exceptionData = ex
        ErrorWindow.CanContinue = canContinue
        ErrorWindow.OccurrenceCount = count
        ErrorWindow.SuppressRequested = False
        If window.ShowDialog() = DialogResult.Retry AndAlso canContinue Then
            If ErrorWindow.SuppressRequested Then
                SyncLock occurrences
                    suppressed.Add(hash)
                End SyncLock
            End If
            SessionTaint.Mark(ex, hash)
            Return Nothing
        End If
        Return ex
    End Function

    ''' <summary>How many times each exception (by <see cref="GetExceptionHash"/>) was caught this session.</summary>
    Private ReadOnly occurrences As New Dictionary(Of String, Integer)
    ''' <summary>Exceptions the user chose to ignore for the rest of the session (swallowed without a window).</summary>
    Private ReadOnly suppressed As New HashSet(Of String)

    ''' <summary>Number of top stack frames that identify "the same" exception.</summary>
    Private Const HashFrames As Integer = 8

    ''' <summary>
    ''' Identifies repeats of the same error: exception type plus its top stack frames (the message is left out,
    ''' it often contains object names or ids that change between repeats).
    ''' </summary>
    Public Function GetExceptionHash(ex As Exception) As String
        ex = Unwrap(ex)
        Dim frames = If(ex.StackTrace, "").Split({vbCrLf, vbLf}, StringSplitOptions.RemoveEmptyEntries) _
                                         .Select(Function(f) f.Trim()) _
                                         .Select(Function(f) If(f.Contains(" in "), f.Substring(0, f.IndexOf(" in ")), f)) _
                                         .Take(HashFrames)
        Return ex.GetType().FullName & "|" & String.Join("|", frames)
    End Function

    ''' <summary>
    ''' The real exception inside reflection and task wrappers. Their own stack only shows the invoke machinery,
    ''' so two different errors raised through the same reflective call would otherwise look identical.
    ''' </summary>
    Private Function Unwrap(ex As Exception) As Exception
        While True
            If TypeOf ex Is TargetInvocationException AndAlso ex.InnerException IsNot Nothing Then
                ex = ex.InnerException
                Continue While
            End If
            Dim aggregate = TryCast(ex, AggregateException)
            If aggregate IsNot Nothing AndAlso aggregate.InnerExceptions.Count = 1 Then
                ex = aggregate.InnerExceptions(0)
                Continue While
            End If
            Return ex
        End While
        Return ex
    End Function

    ''' <summary>
    ''' An ignored exception still goes to the game log (rgl_log) and stdout, in full: type, message and stack trace
    ''' of the exception and all its inner exceptions (wrappers such as TargetInvocationException hide the real
    ''' cause in the inner exception).
    ''' </summary>
    Private Sub LogSuppressed(ex As Exception, count As Integer)
        Dim line = "BetterExceptionWindow: ignored exception (suppressed for this session, #" & count & "): " & ex.ToString()
        Try
            TaleWorlds.Library.Debug.Print(line)
        Catch
        End Try
        Console.WriteLine(line)
    End Sub

    Private Function ReturnsPointer(callback As MethodBase) As Boolean
        Dim info = TryCast(callback, MethodInfo)
        If info Is Nothing Then Return False
        Return info.ReturnType Is GetType(UIntPtr) OrElse info.ReturnType Is GetType(IntPtr)
    End Function
End Module
