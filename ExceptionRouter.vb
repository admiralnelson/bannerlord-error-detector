Imports System.Reflection
Imports System.Windows.Forms
Imports Debug = TaleWorlds.Library.Debug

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
        ' Continuing once after memory corruption is the player's call, but repeating it silently every tick is not.
        Dim canIgnoreForSession = canContinue AndAlso Not IsCorruptedState(ex)
        Dim hash = GetExceptionHash(ex)
        Dim count = 1
        SyncLock occurrences
            If occurrences.TryGetValue(hash, count) Then count += 1 Else count = 1
            occurrences(hash) = count
            If canIgnoreForSession AndAlso suppressed.Contains(hash) Then
                LogSuppressed(ex, hash, count)
                SessionTaint.Mark(hash, Nothing)
                Return Nothing
            End If
        End SyncLock
        Dim context = ExceptionContext.Capture(ex, site)
        context.Log()
        Dim window As New ErrorWindow
        ErrorWindow.exceptionData = ex
        ErrorWindow.Context = context
        ErrorWindow.CanContinue = canContinue
        ErrorWindow.CanIgnoreForSession = canIgnoreForSession
        ErrorWindow.OccurrenceCount = count
        ErrorWindow.SuppressRequested = False
        If window.ShowDialog() = DialogResult.Retry AndAlso canContinue Then
            If ErrorWindow.SuppressRequested AndAlso canIgnoreForSession Then
                SyncLock occurrences
                    suppressed.Add(hash)
                End SyncLock
            End If
            SessionTaint.Mark(hash, context.CulpritModule)
            Return Nothing
        End If
        Return ex
    End Function

    ''' <summary>How many times each exception (by <see cref="GetExceptionHash"/>) was caught this session.</summary>
    Private ReadOnly occurrences As New Dictionary(Of String, Integer)
    ''' <summary>Exceptions the user chose to ignore for the rest of the session (swallowed without a window).</summary>
    Private ReadOnly suppressed As New HashSet(Of String)

    ''' <summary>
    ''' Identifies repeats of the same error: the type and the full stack trace of every exception in the chain
    ''' (outer wrapper and all inner exceptions). A wrapper such as TargetInvocationException has the same outer
    ''' stack for every UI command, and the inner stack stops at the reflective call, so both are needed to keep
    ''' two different errors apart; ignoring one must never hide another. The stack only spans the throw point up
    ''' to the method BEW patched, so it is bounded and stable between repeats.
    ''' Left out: messages (they often contain object names or ids that change between repeats) and
    ''' "in file:line" (only present when a pdb is found).
    ''' </summary>
    Public Function GetExceptionHash(ex As Exception) As String
        Dim parts As New List(Of String)
        Dim seen As New HashSet(Of Exception)
        Dim current = ex
        While current IsNot Nothing AndAlso seen.Add(current)
            parts.Add(current.GetType().FullName)
            parts.AddRange(If(current.StackTrace, "").Split({vbCrLf, vbLf}, StringSplitOptions.RemoveEmptyEntries) _
                                                     .Select(Function(f) f.Trim()) _
                                                     .Select(Function(f) If(f.Contains(" in "), f.Substring(0, f.IndexOf(" in ")), f)))
            current = current.InnerException
        End While
        Return String.Join("|", parts)
    End Function

    ''' <summary>
    ''' The real exception inside reflection and task wrappers. Their own stack only shows the invoke machinery,
    ''' so two different errors raised through the same reflective call would otherwise look identical.
    ''' </summary>
    Public Function Unwrap(ex As Exception) As Exception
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

    ''' <summary>How many times each ignored exception (by hash) was written to the log since it was ignored.</summary>
    Private ReadOnly suppressedLogged As New Dictionary(Of String, Integer)

    ''' <summary>
    ''' An ignored exception still goes to the game log (rgl_log) and stdout. An error that repeats every tick or
    ''' frame would flood the log, so the full text (type, message and stack trace of the exception and all its inner
    ''' exceptions; wrappers such as TargetInvocationException hide the real cause in the inner exception) is written
    ''' on the 1st, 10th, 100th, 1000th... ignored repeat, and one short line otherwise.
    ''' Called inside SyncLock occurrences.
    ''' </summary>
    Private Sub LogSuppressed(ex As Exception, hash As String, count As Integer)
        Dim logged = 0
        suppressedLogged.TryGetValue(hash, logged)
        logged += 1
        suppressedLogged(hash) = logged
        Dim prefix = "BetterExceptionWindow: ignored exception (suppressed for this session, #" & count & "): "
        Dim line As String
        If IsPowerOfTen(logged) Then
            line = prefix & ex.ToString()
        Else
            Dim root = Unwrap(ex)
            line = prefix & root.GetType().FullName & ": " & root.Message & " (full stack trace on ignored repeat 1, 10, 100, ...)"
        End If
        Try
            Debug.Print(line)
        Catch
        End Try
        Console.WriteLine(line)
    End Sub

    Private Function IsPowerOfTen(n As Integer) As Boolean
        If n < 1 Then Return False
        While n Mod 10 = 0
            n \= 10
        End While
        Return n = 1
    End Function

    ''' <summary>
    ''' True when the chain holds an access violation: native code read or wrote invalid memory, and the process
    ''' memory may already be corrupt. (These reach BEW as managed exceptions because the launcher config enables
    ''' legacyCorruptedStateExceptionsPolicy.)
    ''' </summary>
    Public Function IsCorruptedState(ex As Exception) As Boolean
        Dim seen As New HashSet(Of Exception)
        Dim current = ex
        While current IsNot Nothing AndAlso seen.Add(current)
            If TypeOf current Is AccessViolationException Then Return True
            current = current.InnerException
        End While
        Return False
    End Function

    Private Function ReturnsPointer(callback As MethodBase) As Boolean
        Dim info = TryCast(callback, MethodInfo)
        If info Is Nothing Then Return False
        Return info.ReturnType Is GetType(UIntPtr) OrElse info.ReturnType Is GetType(IntPtr)
    End Function
End Module
