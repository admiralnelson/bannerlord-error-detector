Imports System.Reflection
Imports System.Reflection.Emit
Imports System.Runtime.InteropServices
Imports System.Threading
Imports System.Windows.Forms
Imports HarmonyLib
Imports TaleWorlds
Imports TaleWorlds.DotNet
Imports TaleWorlds.Engine
Imports TaleWorlds.MountAndBlade
Imports TaleWorlds.MountAndBlade.View

Public Module Patches
    Dim functionApplicationTick As DynamicMethod = Nothing
    Dim patches
    Dim originalMethods
    Dim harmony_ As Harmony
    Dim bIsPatched = False

    Public Sub InitPatch()
        If bIsPatched Then Exit Sub
        bIsPatched = True

        harmony_ = New Harmony("org.calradia.admiralnelson.betterexceptionwindow")
        Dim originalmethod = AccessTools.Method(GetType(Managed), "ApplicationTick")
        harmony_.PatchAll()

        If Not Debugger.IsAttached Then
            AddHandler Application.ThreadException, AddressOf AppDomain_UnhandledExceptionThr
            AddHandler AppDomain.CurrentDomain.UnhandledException, AddressOf AppDomain_UnhandledException

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)
        End If

        If CatchNative2Managed Then
            PatchNative2Managed1()
            PatchNative2Managed2()
        End If
        patches = harmony_.GetPatchedMethods()

        NativeCodeHandler.Install()
    End Sub
    ''' <summary>
    ''' Adds the breadcrumb hooks. Not done in InitPatch (OnSubModuleLoad): JIT-compiling the patched Agent methods runs
    ''' ActionIndexCache's static constructor, which resolves every act_* animation index through the engine once and
    ''' caches it. Before the game data is loaded those lookups fail, and every pose stays broken for the session
    ''' (characters lie in bind pose in the save menu preview). Called from Main.OnBeforeInitialModuleScreenSetAsRoot and
    ''' when the option is switched on at runtime.
    ''' </summary>
    Public Sub InstallBreadcrumbs()
        If bIsPatched AndAlso harmony_ IsNot Nothing Then Breadcrumbs.Install(harmony_)
    End Sub

    Private latePatchesInstalled As Boolean = False
    ''' <summary>
    ''' Patches on game methods whose JIT compilation runs a TaleWorlds static constructor that asks the engine for
    ''' data (voice types, animation indices): only once the game data is loaded. Called from
    ''' Main.OnBeforeInitialModuleScreenSetAsRoot. See <see cref="OnMissionOnTickPatch"/>.
    ''' </summary>
    Public Sub InstallLatePatches()
        If Not bIsPatched OrElse harmony_ Is Nothing OrElse latePatchesInstalled Then Exit Sub
        latePatchesInstalled = True
        Try
            Dim finalizer = New HarmonyMethod(AccessTools.Method(GetType(OnMissionOnTickPatch), "Finalizer")) With {.priority = Priority.First}
            harmony_.Patch(AccessTools.Method(GetType(Mission), "OnTick"), finalizer:=finalizer)
        Catch ex As Exception
            Console.WriteLine("BetterExceptionWindow: could not patch Mission.OnTick: " & ex.Message)
        End Try
    End Sub
    Public Sub DisableButterlibException()
        If DisableBewButterlibException Then
            If patches IsNot Nothing Then
                For Each x In patches
                    harmony_.Unpatch(x, HarmonyPatchType.Finalizer, "Bannerlord.ButterLib.ExceptionHandler.BEW")
                Next
            End If
        End If
        Try
            Dim butterlibItSelf = GetAssemblyByDll("Bannerlord.ButterLib.dll")
            If butterlibItSelf IsNot Nothing Then
                Dim classItself = butterlibItSelf.GetType("Bannerlord.ButterLib.ExceptionHandler.ExceptionHandlerSubSystem")
                BlockButterlibReEnable(classItself)
                Dim method = classItself.GetMethod("Disable")
                Dim instance = classItself.GetProperty("Instance", BindingFlags.Static Or BindingFlags.Public).GetValue(Nothing)
                method.Invoke(instance, New Object() {})
            End If
        Catch ex As Exception
            MsgBox("unable to disable butterlib exception, please tell admiralnelson about this! " + ex.Message, MsgBoxStyle.Exclamation, "Warning")
        End Try
    End Sub
    Private butterlibEnableBlocked As Boolean = False

    ''' <summary>
    ''' ExceptionHandlerSubSystem.Disable() only lasts until something calls Enable() again (for example when
    ''' ButterLib's subsystem settings are applied). Enable() re-adds ButterLib's finalizers, ordered before BEW's,
    ''' so ButterLib's crash report would show instead of the BEW window and close the game. Skip Enable() for
    ''' the rest of the session.
    ''' </summary>
    Private Sub BlockButterlibReEnable(subSystemType As Type)
        If butterlibEnableBlocked OrElse subSystemType Is Nothing Then Exit Sub
        Dim enable = subSystemType.GetMethod("Enable", BindingFlags.Instance Or BindingFlags.Public)
        If enable Is Nothing Then Exit Sub
        Dim guardHarmony = If(harmony_, New Harmony("org.calradia.admiralnelson.betterexceptionwindow"))
        guardHarmony.Patch(enable, prefix:=New HarmonyMethod(AccessTools.Method(GetType(ButterlibEnableGuard), "Prefix")))
        butterlibEnableBlocked = True
    End Sub

    Public Class ButterlibEnableGuard
        Private Shared Function Prefix() As Boolean
            Return False ' skip ExceptionHandlerSubSystem.Enable()
        End Function
    End Class

    Public Sub Unpatch()
        ' UnpatchAll() without an id removes every mod's Harmony patches, not just ours.
        If harmony_ IsNot Nothing Then harmony_.UnpatchAll(harmony_.Id)
    End Sub

    ''' <summary>
    ''' Hands exceptions over to an attached debugger: removes BEW's Harmony finalizers and unhandled-exception
    ''' handlers, and ButterLib's handler, so nothing catches the exception before the debugger does.
    ''' </summary>
    Public Sub DisableExceptionHandlersForDebugger()
        If bIsPatched Then
            Unpatch()
            RemoveHandler Application.ThreadException, AddressOf AppDomain_UnhandledExceptionThr
            RemoveHandler AppDomain.CurrentDomain.UnhandledException, AddressOf AppDomain_UnhandledException
            patches = Nothing
            bIsPatched = False
        End If
        If CheckIsAssemblyLoaded("Bannerlord.ButterLib.dll") Then DisableButterlibException()
    End Sub
    Private Sub AppDomain_UnhandledException(o As Object, __exception As UnhandledExceptionEventArgs)
        If CatchTick Then
            If __exception IsNot Nothing Then ExceptionRouter.Handle(TryCast(__exception.ExceptionObject, Exception), CatchSite.Unhandled)
        End If
    End Sub
    Private Sub AppDomain_UnhandledExceptionThr(o As Object, __exception As ThreadExceptionEventArgs)
        If CatchTick Then
            If __exception IsNot Nothing Then ExceptionRouter.Handle(__exception.Exception, CatchSite.Unhandled)
        End If
    End Sub
    'native code to managed code exception filter
    Private Sub PatchNative2Managed1()
        Dim autogenerated = GetAssemblyByDll("TaleWorlds.MountAndBlade.AutoGenerated.dll")
        Dim autoGeneratedType = autogenerated.GetTypes().Where(Function(x) x.Name.EndsWith("CallbacksGenerated")).FirstOrDefault()
        Dim autoGeneratedProcedures = autoGeneratedType.GetMethods(BindingFlags.NonPublic Or BindingFlags.Static)
        For Each x In autoGeneratedProcedures
            Dim finaliserMethod = AccessTools.Method(GetType(AutoGeneratedExceptionFilter), "Finalizer")
            harmony_.Patch(x,,,, New HarmonyMethod(finaliserMethod))
        Next
        Debug.WriteLine("Installed exception handler TaleWorlds.MountAndBlade.AutoGenerated.dll (" & autoGeneratedProcedures.Length & " callbacks)")
    End Sub
    Private Sub PatchNative2Managed2()
        Dim autogenerated = GetAssemblyByDll("TaleWorlds.Engine.AutoGenerated.dll")
        Dim autoGeneratedType = autogenerated.GetTypes().Where(Function(x) x.Name.EndsWith("CallbacksGenerated")).FirstOrDefault()
        Dim autoGeneratedProcedures = autoGeneratedType.GetMethods(BindingFlags.NonPublic Or BindingFlags.Static)
        For Each x In autoGeneratedProcedures
            Dim finaliserMethod = AccessTools.Method(GetType(AutoGeneratedExceptionFilter), "Finalizer")
            harmony_.Patch(x,,,, New HarmonyMethod(finaliserMethod))
        Next
        Debug.WriteLine("Installed exception handler TaleWorlds.Engine.AutoGenerated.dll (" & autoGeneratedProcedures.Length & " callbacks)")
    End Sub
    Public Class AutoGeneratedExceptionFilter
        Private Shared Function Finalizer(ByVal __exception As Exception, ByVal __originalMethod As MethodBase) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.NativeCallback, __originalMethod)
        End Function
    End Class
    'harmony patches goes here....
    <HarmonyPatch(GetType(Managed), "ApplicationTick")>
    Public Class OnApplicationTickCorePatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.ApplicationTick)
        End Function
    End Class
    <HarmonyPatch(GetType(ScriptComponentBehavior), "OnTick")>
    Public Class OnComponentBehaviourTickPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.ComponentBehaviourTick)
        End Function
    End Class
    <HarmonyPatch(GetType(TaleWorlds.MountAndBlade.[Module]), "OnApplicationTick")>
    Public Class OnApplicationTickPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.ModuleTick)
        End Function
    End Class
    <HarmonyPatch(GetType(MissionViews.MissionView), "OnMissionScreenTick")>
    Public Class OnMissionScreenTickPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.MissionScreenTick)
        End Function
    End Class
    <HarmonyPatch(GetType(ScreenSystem.ScreenManager), "Tick")>
    Public Class OnFrameTickPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.ScreenTick)
        End Function
    End Class
    <HarmonyPatch(GetType(ScreenSystem.ScreenManager), "Update", New Type() {})>
    Public Class OnUpdatePatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.ScreenUpdate)
        End Function
    End Class
    <HarmonyPatch(GetType(Mission), "Tick")>
    Public Class OnTickMissionPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.MissionTick)
        End Function
    End Class
    ''' <summary>
    ''' Mission.OnTick runs every mission behaviour's OnMissionTick (MissionState.TickMissionAux calls it, not
    ''' Mission.Tick). It sets tickCompleted = False before that loop and only the agent tick at its end sets it back;
    ''' the next frame waits in WaitTickCompletion (while Not tickCompleted: Sleep(1)). An exception from a behaviour
    ''' skips the end, so continuing past it froze the game for good. When the exception is swallowed here,
    ''' tickCompleted is restored (agents simply skip this one frame).
    ''' </summary>
    ''' <remarks>
    ''' No HarmonyPatch attribute: installed by <see cref="InstallLatePatches"/>, not by PatchAll in OnSubModuleLoad.
    ''' Mission.OnTick reads SkinVoiceManager.VoiceType.Drown, and VoiceType only has field initializers
    ''' (beforefieldinit), so JIT-compiling the patched method runs its static constructor right away. Every voice type
    ''' index is then looked up before voice_definitions.xml is loaded and stays wrong for the session: the character
    ''' creation voice button crashes the game (access violation) and war cries are silent (BEW v10.0.0).
    ''' </remarks>
    Public Class OnMissionOnTickPatch
        Private Shared ReadOnly TickCompletedField As FieldInfo = AccessTools.Field(GetType(Mission), "tickCompleted")

        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception, ByVal __instance As Mission) As Exception
            Dim result = ExceptionRouter.Handle(__exception, CatchSite.MissionTick)
            If __exception IsNot Nothing AndAlso result Is Nothing AndAlso __instance IsNot Nothing Then
                Try
                    TickCompletedField?.SetValue(__instance, True)
                Catch
                End Try
            End If
            Return result
        End Function
    End Class
    <HarmonyPatch(GetType(MissionBehavior), "OnMissionTick")>
    Public Class OnMissionTickPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.MissionBehaviourTick)
        End Function
    End Class
    <HarmonyPatch(GetType(MBSubModuleBase), "OnSubModuleLoad")>
    Public Class OnSubModuleLoadPatch
        <HarmonyPriority(Priority.First)>
        Private Shared Function Finalizer(ByVal __exception As Exception) As Exception
            Return ExceptionRouter.Handle(__exception, CatchSite.SubModuleLoad)
        End Function
    End Class
End Module
