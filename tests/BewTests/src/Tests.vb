Imports System.Diagnostics
Imports System.Reflection
Imports SandBox
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.CampaignSystem.AdvancedStartOptions
Imports TaleWorlds.CampaignSystem.CharacterCreationContent
Imports TaleWorlds.Core
Imports TaleWorlds.MountAndBlade
Imports TaleWorlds.ScreenSystem

''' <summary>
''' engine_caches: TaleWorlds types that ask the engine for an index in their static constructor keep that answer for
''' the session. If a mod's Harmony patch makes the JIT run such a constructor before the game data is loaded, every
''' cached index is wrong: SkinVoiceManager.VoiceType (character creation voice button crashes, war cries silent;
''' BEW v10.0.0 did this by patching Mission.OnTick in OnSubModuleLoad) and ActionIndexCache (characters in bind
''' pose; BEW did this once with its breadcrumb hooks). The test compares each cached index with the engine's answer now.
''' Runs at the main menu; its method is only JIT-compiled then, so it does not cause what it checks.
''' </summary>
Public Module EngineCachesTest
    Private Const Name As String = "engine_caches"

    Public Sub Run(writer As ResultWriter)
        Dim voices As New Dictionary(Of String, SkinVoiceManager.SkinVoiceType) From {
            {"Yell", SkinVoiceManager.VoiceType.Yell}, {"Victory", SkinVoiceManager.VoiceType.Victory},
            {"Charge", SkinVoiceManager.VoiceType.Charge}, {"Grunt", SkinVoiceManager.VoiceType.Grunt},
            {"Pain", SkinVoiceManager.VoiceType.Pain}, {"Death", SkinVoiceManager.VoiceType.Death},
            {"Drown", SkinVoiceManager.VoiceType.Drown}}
        For Each pair In voices
            Dim fresh = New SkinVoiceManager.SkinVoiceType(pair.Key).Index
            writer.Check(Name, "voice " & pair.Key, pair.Value.Index = fresh AndAlso fresh >= 0,
                         "cached " & pair.Value.Index & ", engine now " & fresh)
        Next
        Dim actions As New Dictionary(Of String, ActionIndexCache) From {
            {"act_inventory_idle", ActionIndexCache.act_inventory_idle},
            {"act_command_leftstance", ActionIndexCache.act_command_leftstance}}
        For Each pair In actions
            Dim fresh = ActionIndexCache.Create(pair.Key).Index
            writer.Check(Name, "action " & pair.Key, pair.Value.Index = fresh AndAlso fresh >= 0,
                         "cached " & pair.Value.Index & ", engine now " & fresh)
        Next
    End Sub
End Module

''' <summary>
''' facegen_voice: the player's report. New sandbox campaign, character creation up to the face generator, then the
''' voice button (IFaceGeneratorHandler.MakeVoice, what FaceGenVM.ExecuteHearCurrentVoiceSample calls) several times.
''' With broken voice indices the engine reads invalid memory and the game closes: no done marker, the runner script
''' reports a crash. Driving creation follows WarbandDateTime's CreationDriver.
''' </summary>
Public Module FaceGenVoiceTest
    Private Const Name As String = "facegen_voice"
    Private Const Presses As Integer = 12

    Public Function Steps(writer As ResultWriter) As IEnumerable(Of [Step])
        Dim list As New List(Of [Step])
        list.Add([Step].Once("start_new_game", Sub()
                                                   MBGameManager.StartNewGame(New SandBoxGameManager(New SandBoxGameManager.CampaignCreatorDelegate(
                                                       Function() New Campaign(CampaignGameMode.Campaign, New AdvancedStartOptionsData()))))
                                               End Sub))
        list.Add(SkipIntroVideo(writer))
        list.Add(ToFaceGenerator(writer))
        list.Add([Step].Pause("settle_face_generator", 3))
        list.Add(PressVoice(writer))
        list.Add([Step].Pause("wait_after_voices", 3))
        list.Add([Step].Once("still_running", Sub() writer.Check(Name, "game still running after " & Presses & " voice samples", True, "no crash")))
        Return list
    End Function

    ''' <summary>SandBoxGameManager plays the intro video first; StopVideo on the screen's player ends it.</summary>
    Private Function SkipIntroVideo(writer As ResultWriter) As [Step]
        Dim clock = Stopwatch.StartNew()
        Dim nextTry = 0.0
        Return New [Step]("skip_intro_video", Function()
                                                  Dim state = GameStateManager.Current?.ActiveState
                                                  If TypeOf state Is CharacterCreationState Then Return StepResult.Done
                                                  If Not TypeOf state Is VideoPlaybackState OrElse clock.Elapsed.TotalSeconds < nextTry Then Return StepResult.Continue
                                                  Dim screen As Object = ScreenManager.TopScreen
                                                  Dim player = FindField(screen, "_videoPlayerView")
                                                  If player Is Nothing Then Return StepResult.Continue
                                                  player.GetType().GetMethod("StopVideo", BindingFlags.Public Or BindingFlags.Instance, Nothing, Type.EmptyTypes, Nothing)?.Invoke(player, Nothing)
                                                  nextTry = clock.Elapsed.TotalSeconds + 3
                                                  writer.Write("stage", "name", "intro_video_stop")
                                                  Return StepResult.Continue
                                              End Function, 600)
    End Function

    ''' <summary>Picks a culture, then NextStage until the face generator stage is current.</summary>
    Private Function ToFaceGenerator(writer As ResultWriter) As [Step]
        Dim cultureSet = False
        Dim calls = 0
        Return New [Step]("to_face_generator", Function()
                                                   Dim cc = TryCast(GameStateManager.Current?.ActiveState, CharacterCreationState)
                                                   If cc Is Nothing Then Return StepResult.Continue
                                                   Dim manager = cc.CharacterCreationManager
                                                   If TypeOf manager.CurrentStage Is CharacterCreationFaceGeneratorStage Then
                                                       writer.Write("stage", "name", "face_generator", "next_stage_calls", calls)
                                                       Return StepResult.Done
                                                   End If
                                                   If Not cultureSet Then
                                                       Dim content = manager.CharacterCreationContent
                                                       Dim cultures = content.GetCultures().ToList()
                                                       If cultures.Count = 0 Then Return StepResult.Fail("character creation offers no culture")
                                                       Dim culture = If(cultures.FirstOrDefault(Function(c) c.StringId = "empire"), cultures(0))
                                                       content.SetSelectedCulture(culture, manager)
                                                       cultureSet = True
                                                       writer.Write("stage", "name", "culture_selected", "culture", culture.StringId)
                                                       Return StepResult.Wait(0.5)
                                                   End If
                                                   If calls > manager.GetTotalStagesCount() Then Return StepResult.Fail("no face generator stage after " & calls & " NextStage calls")
                                                   writer.Write("stage", "name", "next_stage", "from", If(manager.CurrentStage?.GetType().Name, "(none)"))
                                                   manager.NextStage()
                                                   calls += 1
                                                   Return StepResult.Wait(0.5)
                                               End Function, 300)
    End Function

    ''' <summary>
    ''' The face generator's view (CharacterCreationScreen._currentStageView._faceGeneratorView, a BodyGeneratorView)
    ''' implements IFaceGeneratorHandler; MakeVoice plays a random combat voice through AgentVisuals.MakeRandomVoiceForFacegen.
    ''' </summary>
    Private Function PressVoice(writer As ResultWriter) As [Step]
        Dim presses = 0
        Return New [Step]("press_voice", Function()
                                             Dim handler = FindHandler(ScreenManager.TopScreen, 3)
                                             If handler Is Nothing Then Return StepResult.Fail("no IFaceGeneratorHandler under " & ScreenManager.TopScreen?.GetType().FullName)
                                             If presses >= Presses Then Return StepResult.Done
                                             presses += 1
                                             writer.Write("stage", "name", "make_voice", "press", presses)
                                             handler.MakeVoice()
                                             Return StepResult.Wait(0.5)
                                         End Function, 120)
    End Function

    Private Function FindHandler(root As Object, depth As Integer) As IFaceGeneratorHandler
        If root Is Nothing Then Return Nothing
        Dim handler = TryCast(root, IFaceGeneratorHandler)
        If handler IsNot Nothing Then Return handler
        If depth = 0 Then Return Nothing
        Dim type = root.GetType()
        While type IsNot Nothing AndAlso type IsNot GetType(Object)
            For Each field In type.GetFields(BindingFlags.Instance Or BindingFlags.Public Or BindingFlags.NonPublic Or BindingFlags.DeclaredOnly)
                If field.FieldType.IsValueType OrElse field.FieldType Is GetType(String) Then Continue For
                Dim found = FindHandler(field.GetValue(root), depth - 1)
                If found IsNot Nothing Then Return found
            Next
            type = type.BaseType
        End While
        Return Nothing
    End Function

    Private Function FindField(root As Object, name As String) As Object
        Dim type = root?.GetType()
        While type IsNot Nothing
            Dim field = type.GetField(name, BindingFlags.Instance Or BindingFlags.Public Or BindingFlags.NonPublic Or BindingFlags.DeclaredOnly)
            If field IsNot Nothing Then Return field.GetValue(root)
            type = type.BaseType
        End While
        Return Nothing
    End Function
End Module
