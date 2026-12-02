Imports System.IO
Imports System.Reflection
Imports System.Threading
Imports Debug = TaleWorlds.Library.Debug
Imports HarmonyLib
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Converters
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.GameState
Imports TaleWorlds.Core
Imports TaleWorlds.ModuleManager
Imports TaleWorlds.MountAndBlade

''' <summary>What an exception most likely interrupted, judged from its stack and the game state.</summary>
Public Enum ImpactKind
    Unknown
    ''' <summary>Only interface code (view models, Gauntlet, screens): the campaign world is probably untouched.</summary>
    UserInterface
    ''' <summary>A campaign action or event was interrupted: the world may be half-changed.</summary>
    WorldChange
    ''' <summary>The error happened in a battle or other mission.</summary>
    Mission
    ''' <summary>The error happened while saving: saving again will most likely fail the same way.</summary>
    DuringSave
    ''' <summary>The error happened while loading: the campaign may be only partly initialised.</summary>
    DuringLoad
    ''' <summary>The error happened while modules were loading (no game yet).</summary>
    ModuleLoad
End Enum

''' <summary>
''' What the game was doing when an exception was caught. Captured before the error window opens; every field is
''' read defensively (a failing read leaves its default) so capturing can never throw.
''' </summary>
Public Class ExceptionContext
    <JsonConverter(GetType(StringEnumConverter))>
    Public Property Site As CatchSite
    Public Property OnMainThread As Boolean
    ''' <summary>Type name of the active game state (MapState, MissionState, a loading state...), or "".</summary>
    Public Property GameState As String = ""
    Public Property HasCampaign As Boolean
    Public Property InMission As Boolean
    ''' <summary>Id of the open game menu on the campaign map, or "".</summary>
    Public Property GameMenu As String = ""
    Public Property InPlayerEncounter As Boolean
    Public Property IsSaving As Boolean
    ''' <summary>Campaign time mode when the exception was caught, with "(locked)" when the game had locked it, or "".</summary>
    Public Property TimeMode As String = ""
    ''' <summary>Id of the community module whose code threw (top non-game frame), or "" when none was found.</summary>
    Public Property CulpritModule As String = ""
    ''' <summary>Assembly of that frame.</summary>
    Public Property CulpritAssembly As String = ""
    <JsonConverter(GetType(StringEnumConverter))>
    Public Property Impact As ImpactKind = ImpactKind.Unknown
    ''' <summary>Innermost campaign action on the stack, e.g. "KillCharacterAction.ApplyInternal", or "".</summary>
    Public Property InterruptedAction As String = ""
    ''' <summary>Innermost campaign event dispatch on the stack, e.g. "CampaignEventDispatcher.OnHeroKilled", or "".</summary>
    Public Property InterruptedEvent As String = ""
    ''' <summary>What the interrupted event was about: its arguments, e.g. "garrison_party_1" for QuarterDailyPartyTick, or "".</summary>
    Public Property InterruptedEventArgs As String = ""
    ''' <summary>The argument objects of the interrupted event, for the integrity check (involved objects). Not written to reports.</summary>
    <JsonIgnore>
    Public Property InterruptedEventObjects As Object() = Nothing
    ''' <summary>The last recorded campaign events and actions, newest first (see Breadcrumbs).</summary>
    Public Property RecentEvents As New List(Of String)
    ''' <summary>"Type.Method (module)" of the campaign event listener that threw, or "".</summary>
    Public Property ThrowingListener As String = ""
    ''' <summary>Listeners of the same event that never ran because of it (see EventListeners).</summary>
    Public Property SkippedListeners As New List(Of String)
    ''' <summary>Number of listeners on that event.</summary>
    Public Property ListenerCount As Integer
    ''' <summary>
    ''' Game methods on the stack that other mods patched with Harmony, innermost first, as
    ''' "Type.Method: Module (kind PatchType.PatchMethod), ...". The stack only shows such a method as "Method_PatchN";
    ''' code from a transpiler runs as part of the method itself, so an error that seems to come from game code can
    ''' come from one of these mods. BEW's own patches are left out.
    ''' </summary>
    Public Property PatchedMethods As New List(Of String)
    ''' <summary>
    ''' Ids of the modules with a transpiler on a game method on the stack. The stack never shows them (their code runs
    ''' as part of the game method), so the mod list marks them as possible culprits.
    ''' </summary>
    Public Property TranspilerModules As New List(Of String)
    ''' <summary>
    ''' When no culprit module was found: "Module (transpiler Type.Method), ..." of the transpilers on the game method that
    ''' threw (the innermost non-framework frame). Their code is part of that method, so they are the likely culprit.
    ''' </summary>
    Public Property PossibleCulprit As String = ""
    ''' <summary>World integrity check run when the error was caught; Nothing when it could not run (no campaign, worker thread).</summary>
    Public Property IntegrityResults As List(Of IntegrityCheckResult) = Nothing
    ''' <summary>Emergency save verdict, set by the error window after the integrity check.</summary>
    Public Property SaveAdvice As SaveAdvice = Nothing

    Private Shared mainThreadId As Integer = -1

    ''' <summary>True on the game thread (and before the first tick, when it is not known yet).</summary>
    Public Shared ReadOnly Property IsMainThread As Boolean
        Get
            Return mainThreadId = -1 OrElse Thread.CurrentThread.ManagedThreadId = mainThreadId
        End Get
    End Property

    ''' <summary>
    ''' Called on every application tick (Main.OnApplicationTick), which runs on the game thread; only the first call
    ''' counts. OnSubModuleLoad is not used: modules load on a different thread than the one that ticks the game.
    ''' </summary>
    Public Shared Sub RegisterMainThread()
        If mainThreadId = -1 Then mainThreadId = Thread.CurrentThread.ManagedThreadId
    End Sub

    Public Shared Function Capture(ex As Exception, site As CatchSite) As ExceptionContext
        Dim context As New ExceptionContext With {
            .Site = site,
            .OnMainThread = (mainThreadId = -1 OrElse Thread.CurrentThread.ManagedThreadId = mainThreadId)
        }
        Try
            context.GameState = If(GameStateManager.Current?.ActiveState?.GetType().Name, "")
        Catch
        End Try
        Try
            context.InMission = Mission.Current IsNot Nothing
        Catch
        End Try
        Try
            Dim current = Campaign.Current
            context.HasCampaign = current IsNot Nothing
            If current IsNot Nothing Then
                context.InPlayerEncounter = current.PlayerEncounter IsNot Nothing
                context.IsSaving = current.SaveHandler IsNot Nothing AndAlso current.SaveHandler.IsSaving
                context.TimeMode = current.TimeControlMode.ToString() & If(current.TimeControlModeLock, " (locked)", "")
                Dim map = TryCast(GameStateManager.Current?.ActiveState, MapState)
                If map IsNot Nothing AndAlso map.AtMenu Then context.GameMenu = If(map.GameMenuId, "")
            End If
        Catch
        End Try
        Dim frames As New List(Of StackFrame)
        Try
            frames = ChainFrames(ex)
        Catch
        End Try
        Try
            For Each frame In frames
                Dim asm = FrameMethod(frame)?.DeclaringType?.Assembly
                If asm Is Nothing OrElse IsFrameworkAssembly(asm) Then Continue For
                Dim moduleId = ModuleIdOf(asm)
                If moduleId = "" Then
                    If asm.GetName().Name.StartsWith("TaleWorlds.") Then Continue For ' game assembly from bin\
                ElseIf IsOfficialModule(moduleId) Then
                    Continue For
                End If
                context.CulpritAssembly = asm.GetName().Name
                context.CulpritModule = If(moduleId = "", context.CulpritAssembly, moduleId)
                Exit For
            Next
        Catch
        End Try
        Try
            Classify(context, frames)
        Catch
        End Try
        Try
            ReadEventArgs(context, frames)
        Catch
        End Try
        Try
            context.PatchedMethods = DescribePatchedFrames(frames, context.TranspilerModules)
        Catch
        End Try
        Try
            If context.CulpritModule = "" Then context.PossibleCulprit = TranspilersOfThrowingMethod(frames)
        Catch
        End Try
        Try
            ' Reflection over live campaign objects: only on the game thread, where the world is frozen.
            If context.OnMainThread AndAlso context.InterruptedEvent <> "" Then
                Dim listeners = EventListeners.Analyze(frames, AddressOf ModuleIdOf)
                If listeners IsNot Nothing Then
                    context.ThrowingListener = listeners.Thrower
                    context.SkippedListeners = listeners.Skipped
                    context.ListenerCount = listeners.Total
                End If
            End If
        Catch
        End Try
        Try
            context.RecentEvents = Breadcrumbs.Snapshot()
        Catch
        End Try
        Return context
    End Function

    ''' <summary>
    ''' The arguments of the innermost CampaignEventDispatcher call on the stack, from the slot Breadcrumbs keeps for each
    ''' dispatcher method on this thread. Capture runs in the finalizer, on the thread that threw, so it is that call.
    ''' </summary>
    Private Shared Sub ReadEventArgs(context As ExceptionContext, frames As List(Of StackFrame))
        If context.InterruptedEvent = "" Then Return
        For Each frame In frames
            Dim method = FrameMethod(frame)
            If method?.DeclaringType IsNot GetType(CampaignEventDispatcher) Then Continue For
            Dim args = Breadcrumbs.InFlightArgs(method)
            If args IsNot Nothing Then
                context.InterruptedEventObjects = args
                context.InterruptedEventArgs = Breadcrumbs.DescribeArgs(args)
            End If
            Return
        Next
    End Sub

    ''' <summary>Sets Impact, InterruptedAction and InterruptedEvent from the frames and the captured state.</summary>
    Private Shared Sub Classify(context As ExceptionContext, frames As List(Of StackFrame))
        Dim duringLoad = False, duringSave = context.IsSaving, worldChange = False, userInterface = False
        For Each frame In frames
            Dim method = FrameMethod(frame)
            Dim type = method?.DeclaringType
            If type Is Nothing Then Continue For
            While type.DeclaringType IsNot Nothing ' closures and iterators: use the type that declares them
                type = type.DeclaringType
            End While
            Dim ns = If(type.Namespace, "")
            Dim name = method.Name

            If ns = "TaleWorlds.CampaignSystem.Actions" Then
                If context.InterruptedAction = "" Then context.InterruptedAction = type.Name & "." & name
                worldChange = True
            ElseIf type.FullName = "TaleWorlds.CampaignSystem.CampaignEventDispatcher" Then
                If context.InterruptedEvent = "" Then context.InterruptedEvent = type.Name & "." & name
                worldChange = True
            ElseIf (type.Name = "MapEvent" AndAlso (name.StartsWith("Finalize") OrElse name = "FinishBattle")) OrElse
                   (type.Name = "Army" AndAlso name.StartsWith("Disperse")) OrElse
                   (type.Name = "MobileParty" AndAlso name = "RemoveParty") OrElse
                   (type.Name = "PlayerEncounter" AndAlso name = "Finish") OrElse
                   type.Name = "SiegeEvent" Then
                worldChange = True
            End If

            If ns.StartsWith("TaleWorlds.SaveSystem.Load") OrElse
               (type.Name = "MBSaveLoad" AndAlso name.StartsWith("Load")) OrElse
               name = "OnGameLoaded" OrElse name = "OnAfterGameLoaded" OrElse
               (type.Name = "CampaignBehaviorManager" AndAlso name = "LoadBehaviorData") Then
                duringLoad = True
            End If
            If ns.StartsWith("TaleWorlds.SaveSystem.Save") OrElse type.Name = "SaveHandler" OrElse
               (type.Name = "MBSaveLoad" AndAlso name.Contains("Save")) OrElse
               (type.Name = "CampaignBehaviorDataStore" AndAlso name = "SaveBehaviorData") Then
                duringSave = True
            End If
            If ns.Contains("ViewModelCollection") OrElse ns.Contains("GauntletUI") OrElse ns.Contains(".View") OrElse
               ns.StartsWith("TaleWorlds.ScreenSystem") Then
                userInterface = True
            End If
        Next

        Dim missionSite = context.Site = CatchSite.MissionTick OrElse context.Site = CatchSite.MissionBehaviourTick OrElse
                          context.Site = CatchSite.MissionScreenTick
        If duringLoad Then
            context.Impact = ImpactKind.DuringLoad
        ElseIf duringSave Then
            context.Impact = ImpactKind.DuringSave
        ElseIf context.Site = CatchSite.SubModuleLoad Then
            context.Impact = ImpactKind.ModuleLoad
        ElseIf worldChange Then
            context.Impact = ImpactKind.WorldChange
        ElseIf missionSite OrElse context.InMission Then
            context.Impact = ImpactKind.Mission
        ElseIf userInterface Then
            context.Impact = ImpactKind.UserInterface
        End If
    End Sub

    ''' <summary>
    ''' Frames of the whole exception chain: the innermost exception first (it is where the error really happened),
    ''' each exception's frames from the throw point outwards.
    ''' </summary>
    Friend Shared Function ChainFrames(ex As Exception) As List(Of StackFrame)
        Dim chain As New List(Of Exception)
        Dim seen As New HashSet(Of Exception)
        Dim current = ex
        While current IsNot Nothing AndAlso seen.Add(current)
            chain.Add(current)
            current = current.InnerException
        End While
        chain.Reverse()
        Dim frames As New List(Of StackFrame)
        For Each item In chain
            Dim itemFrames = New StackTrace(item, False).GetFrames()
            If itemFrames IsNot Nothing Then frames.AddRange(itemFrames)
        Next
        Return frames
    End Function

    ''' <summary>
    ''' The method a frame belongs to. A method patched by Harmony runs as a generated replacement (shown as
    ''' "Type.Method_PatchN") with no declaring type; this maps it back to the original method.
    ''' </summary>
    Friend Shared Function FrameMethod(frame As StackFrame) As MethodBase
        Try
            Return If(Harmony.GetOriginalMethodFromStackframe(frame), frame.GetMethod())
        Catch
            Return frame.GetMethod()
        End Try
    End Function

    Private Const BewHarmonyId As String = "org.calradia.admiralnelson.betterexceptionwindow"
    ''' <summary>A Harmony patch of BEW itself (finalizers that catch errors, breadcrumb prefixes): never the cause.</summary>
    Friend Shared Function IsBewPatch(patch As Patch) As Boolean
        If patch Is Nothing Then Return False
        If patch.owner = BewHarmonyId Then Return True
        Dim asm = patch.PatchMethod?.DeclaringType?.Assembly
        Return asm IsNot Nothing AndAlso asm Is GetType(ExceptionContext).Assembly
    End Function

    ''' <summary>See <see cref="PatchedMethods"/>.</summary>
    Private Shared Function DescribePatchedFrames(frames As List(Of StackFrame), transpilerModules As List(Of String)) As List(Of String)
        Dim result As New List(Of String)
        Dim seen As New HashSet(Of MethodBase)
        For Each frame In frames
            Dim raw = frame.GetMethod()
            Dim original = FrameMethod(frame)
            If original Is Nothing OrElse (raw IsNot Nothing AndAlso raw.Equals(original)) Then Continue For ' not patched
            If Not seen.Add(original) Then Continue For
            Dim info = Harmony.GetPatchInfo(original)
            If info Is Nothing Then Continue For
            Dim owners As New List(Of String)
            AddPatchOwners(owners, info.Transpilers, "transpiler", transpilerModules)
            AddPatchOwners(owners, info.Prefixes, "prefix", Nothing)
            AddPatchOwners(owners, info.Postfixes, "postfix", Nothing)
            AddPatchOwners(owners, info.Finalizers, "finalizer", Nothing)
            If owners.Count = 0 Then Continue For
            result.Add(If(original.DeclaringType?.Name, "?") & "." & original.Name & ": " & String.Join(", ", owners))
        Next
        Return result
    End Function

    ''' <summary>See <see cref="PossibleCulprit"/>.</summary>
    Private Shared Function TranspilersOfThrowingMethod(frames As List(Of StackFrame)) As String
        For Each frame In frames
            Dim original = FrameMethod(frame)
            Dim asm = original?.DeclaringType?.Assembly
            If asm Is Nothing OrElse IsFrameworkAssembly(asm) Then Continue For ' e.g. a List indexer the method called
            Dim raw = frame.GetMethod()
            If raw IsNot Nothing AndAlso raw.Equals(original) Then Return "" ' not patched
            Dim info = Harmony.GetPatchInfo(original)
            If info Is Nothing Then Return ""
            Dim owners As New List(Of String)
            AddPatchOwners(owners, info.Transpilers, "transpiler", Nothing)
            Return String.Join(", ", owners)
        Next
        Return ""
    End Function

    Private Shared Sub AddPatchOwners(owners As List(Of String), patches As IEnumerable(Of Patch), kind As String,
                                      ownerModules As List(Of String))
        If patches Is Nothing Then Return
        For Each patch In patches
            If patch Is Nothing OrElse patch.owner = BewHarmonyId Then Continue For
            Dim method = patch.PatchMethod
            Dim asm = method?.DeclaringType?.Assembly
            Dim moduleId = If(asm Is Nothing, "", ModuleIdOf(asm))
            If ownerModules IsNot Nothing AndAlso moduleId <> "" AndAlso Not ownerModules.Contains(moduleId) Then ownerModules.Add(moduleId)
            Dim name = If(moduleId <> "", moduleId, If(asm?.GetName().Name, If(patch.owner, "?")))
            owners.Add(name & " (" & kind & " " & If(method?.DeclaringType?.Name, "?") & "." & If(method?.Name, "?") & ")")
        Next
    End Sub

    Friend Shared Function IsFrameworkAssembly(asm As Assembly) As Boolean
        If asm.IsDynamic Then Return True ' Harmony patch wrappers and other generated code
        Dim name = asm.GetName().Name
        Return name = "mscorlib" OrElse name = "netstandard" OrElse name.StartsWith("System") OrElse
               name.StartsWith("Microsoft.") OrElse name = "0Harmony" OrElse name.StartsWith("MonoMod") OrElse
               name.StartsWith("Mono.Cecil")
    End Function

    Private Shared ReadOnly moduleIds As New Dictionary(Of Assembly, String)

    ''' <summary>Id of the module an assembly was loaded from (the nearest SubModule.xml above it), or "".</summary>
    Friend Shared Function ModuleIdOf(asm As Assembly) As String
        SyncLock moduleIds
            Dim cached As String = Nothing
            If moduleIds.TryGetValue(asm, cached) Then Return cached
            Dim id = ""
            Try
                Dim dir = Path.GetDirectoryName(asm.Location)
                For level = 0 To 4
                    If String.IsNullOrEmpty(dir) Then Exit For
                    Dim manifest = Path.Combine(dir, "SubModule.xml")
                    If File.Exists(manifest) Then
                        id = If(XDocument.Load(manifest).Root?.Element("Id")?.Attribute("value")?.Value, "")
                        Exit For
                    End If
                    dir = Path.GetDirectoryName(dir)
                Next
            Catch
            End Try
            moduleIds(asm) = id
            Return id
        End SyncLock
    End Function

    Private Shared Function IsOfficialModule(moduleId As String) As Boolean
        Try
            Dim info = ModuleHelper.GetModuleInfo(moduleId)
            Return info IsNot Nothing AndAlso info.IsOfficial
        Catch
            Return False
        End Try
    End Function

    ''' <summary>One line for rgl_log and stdout.</summary>
    Public Function Describe() As String
        Return "impact=" & Impact.ToString() &
               " action=" & If(InterruptedAction = "", "-", InterruptedAction) &
               " event=" & If(InterruptedEvent = "", "-", InterruptedEvent) &
               " site=" & Site.ToString() &
               " thread=" & If(OnMainThread, "main", "worker") &
               " state=" & If(GameState = "", "-", GameState) &
               " campaign=" & YesNo(HasCampaign) &
               " mission=" & YesNo(InMission) &
               " menu=" & If(GameMenu = "", "-", GameMenu) &
               " encounter=" & YesNo(InPlayerEncounter) &
               " saving=" & YesNo(IsSaving) &
               " time=" & If(TimeMode = "", "-", TimeMode.Replace(" ", "")) &
               " culprit=" & If(CulpritModule = "", If(PossibleCulprit = "", "-", "-, possibly " & PossibleCulprit), CulpritModule & If(CulpritAssembly <> CulpritModule, " (" & CulpritAssembly & ")", ""))
    End Function

    Public Sub Log()
        WriteLog("BetterExceptionWindow: exception context: " & Describe())
        If InterruptedEventArgs <> "" Then WriteLog("BetterExceptionWindow:   event arguments: " & InterruptedEventArgs)
        If ThrowingListener <> "" Then
            WriteLog("BetterExceptionWindow:   listener that threw: " & ThrowingListener &
                     " (" & SkippedListeners.Count & " of " & ListenerCount & " listeners skipped)")
            For Each listener In SkippedListeners
                WriteLog("BetterExceptionWindow:   skipped listener " & listener)
            Next
        End If
        For Each patched In PatchedMethods
            WriteLog("BetterExceptionWindow:   patched method on the stack " & patched)
        Next
        For Each crumb In RecentEvents.Take(10)
            WriteLog("BetterExceptionWindow:   breadcrumb " & crumb)
        Next
    End Sub

    ''' <summary>
    ''' Runs the world integrity check and logs it. Called by the error window once its page is shown (so the busy
    ''' state is visible), on the window's thread: the game thread when the error was caught there. RunAll returns
    ''' Nothing on any other thread or without a campaign. The window only opens for errors that are not ignored, so
    ''' the checks do not run on every repeat.
    ''' </summary>
    Public Sub RunIntegrityCheck()
        If Not HasCampaign Then Exit Sub
        IntegrityResults = IntegrityCheck.RunAll(environmentOnly:=(Impact = ImpactKind.DuringLoad), involved:=InterruptedEventObjects) ' a half-loaded world would only give false findings
        If IntegrityResults Is Nothing Then Exit Sub
        For Each line In IntegrityCheck.Describe(IntegrityResults).Split({vbCrLf, vbLf}, StringSplitOptions.RemoveEmptyEntries)
            WriteLog("BetterExceptionWindow:   " & line.Trim())
        Next
    End Sub

    Friend Shared Sub WriteLog(line As String)
        Try
            Debug.Print(line)
        Catch
        End Try
        Console.WriteLine(line)
    End Sub

    Private Shared Function YesNo(value As Boolean) As String
        Return If(value, "yes", "no")
    End Function
End Class
