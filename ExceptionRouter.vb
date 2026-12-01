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
        Dim window As New ErrorWindow
        ErrorWindow.exceptionData = ex
        ErrorWindow.CanContinue = canContinue
        If window.ShowDialog() = DialogResult.Retry AndAlso canContinue Then Return Nothing
        Return ex
    End Function

    Private Function ReturnsPointer(callback As MethodBase) As Boolean
        Dim info = TryCast(callback, MethodInfo)
        If info Is Nothing Then Return False
        Return info.ReturnType Is GetType(UIntPtr) OrElse info.ReturnType Is GetType(IntPtr)
    End Function
End Module
