
Imports System.IO
Imports System.Reflection
Imports System.Security.Cryptography
Imports System.Xml
Imports Microsoft.VisualBasic.FileIO
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Linq
Imports TaleWorlds.Core
Imports TaleWorlds.Library
Imports System.Runtime.CompilerServices
Imports System.IO.Compression
Imports TaleWorlds.ModuleManager
Imports System.Windows.Forms
Imports TaleWorlds
Imports System.Web
Imports System.Drawing
Imports System.Drawing.Imaging
Imports System.Text
Imports Encoder = System.Drawing.Imaging.Encoder

Public Module Util
    Public AllowInDebugger As Boolean = True
    Public CatchOnApplicationTick As Boolean = True
    Public CatchOnMissionScreenTick As Boolean = True
    Public CatchOnFrameTick As Boolean = True
    Public CatchTick As Boolean = True
    Public CatchComponentBehaviourTick As Boolean = True
    Public CatchGlobalTick As Boolean = True
    Public CatchNative2Managed As Boolean = True
    Public DisableBewButterlibException As Boolean = True
    Public IsFirstTime As Boolean = True
    Public EnableStdoutConsole As Boolean = False
    Public EnableLogger As Boolean = True
    Public ShowHardCrashPrompt As Boolean = False
    ''' <summary>Capture rgl_log live from the engine instead of reading the file at crash time.</summary>
    Public StreamGameLog As Boolean = False
    ''' <summary>Record every managed Debug.Print (all log levels, incl. ones the engine filters out).</summary>
    Public CaptureVerboseLog As Boolean = False
    ''' <summary>Record the last campaign events and actions for error reports (see Breadcrumbs).</summary>
    Public RecordBreadcrumbs As Boolean = True
    ''' <summary>"Ask an AI agent": the player develops a mod (last choice in the error window).</summary>
    Public AiDeveloperMode As Boolean = False
    ''' <summary>Id of the mod the player develops, for the AI agent request, or "".</summary>
    Public AiDeveloperModule As String = ""

    Public Sub ReadConfig()
        Try
            Dim data = File.ReadAllText(BewConfigPath)
            Dim configData = JObject.Parse(data)
            ' Missing keys keep their default instead of silently becoming False.
            Dim readBool = Function(key As String, current As Boolean) As Boolean
                               Dim token = configData(key)
                               If token Is Nothing OrElse token.Type <> JTokenType.Boolean Then Return current
                               Return CBool(token)
                           End Function
            AllowInDebugger = readBool("AllowInDebugger", AllowInDebugger)
            CatchOnApplicationTick = readBool("CatchOnApplicationTick", CatchOnApplicationTick)
            CatchOnMissionScreenTick = readBool("CatchOnMissionScreenTick", CatchOnMissionScreenTick)
            CatchOnFrameTick = readBool("CatchOnFrameTick", CatchOnFrameTick)
            CatchTick = readBool("CatchTick", CatchTick)
            CatchComponentBehaviourTick = readBool("CatchComponentBehaviourTick", CatchComponentBehaviourTick)
            CatchGlobalTick = readBool("CatchGlobalTick", CatchGlobalTick)
            CatchNative2Managed = readBool("CatchNative2Managed", CatchNative2Managed)
            IsFirstTime = readBool("IsFirstTime", IsFirstTime)
            DisableBewButterlibException = readBool("DisableBewButterlibException", DisableBewButterlibException)
            ' Saved as "EnableConsole"; older code read "EnableStdoutConsole".
            EnableStdoutConsole = readBool("EnableConsole", readBool("EnableStdoutConsole", EnableStdoutConsole))
            EnableLogger = readBool("EnableLogger", EnableLogger)
            ShowHardCrashPrompt = readBool("ShowHardCrashPrompt", ShowHardCrashPrompt)
            StreamGameLog = readBool("StreamGameLog", StreamGameLog)
            CaptureVerboseLog = readBool("CaptureVerboseLog", CaptureVerboseLog)
            RecordBreadcrumbs = readBool("RecordBreadcrumbs", RecordBreadcrumbs)
            AiDeveloperMode = readBool("AiDeveloperMode", AiDeveloperMode)
            Dim moduleToken = configData("AiDeveloperModule")
            If moduleToken IsNot Nothing AndAlso moduleToken.Type = JTokenType.String Then AiDeveloperModule = CStr(moduleToken)
        Catch ex As Exception
            Console.WriteLine("unable to read the config. It's ok")
        End Try
    End Sub
    Public Sub SaveSettings()
        Try
            Dim config As New Dictionary(Of String, Object)
            config.Add("AllowInDebugger", AllowInDebugger)
            config.Add("CatchOnApplicationTick", CatchOnApplicationTick)
            config.Add("CatchOnMissionScreenTick", CatchOnMissionScreenTick)
            config.Add("CatchOnFrameTick", CatchOnFrameTick)
            config.Add("CatchTick", CatchTick)
            config.Add("CatchComponentBehaviourTick", CatchComponentBehaviourTick)
            config.Add("CatchGlobalTick", CatchGlobalTick)
            config.Add("CatchNative2Managed", CatchNative2Managed)
            config.Add("IsFirstTime", IsFirstTime)
            config.Add("DisableBewButterlibException", DisableBewButterlibException)
            config.Add("EnableConsole", EnableStdoutConsole)
            config.Add("EnableLogger", EnableLogger)
            config.Add("ShowHardCrashPrompt", ShowHardCrashPrompt)
            config.Add("StreamGameLog", StreamGameLog)
            config.Add("CaptureVerboseLog", CaptureVerboseLog)
            config.Add("RecordBreadcrumbs", RecordBreadcrumbs)
            config.Add("AiDeveloperMode", AiDeveloperMode)
            config.Add("AiDeveloperModule", AiDeveloperModule)
            File.WriteAllText(BewConfigPath, ToJson(config))
        Catch ex As Exception
            Console.WriteLine("cannot write config " & ex.Message)
        End Try
    End Sub
    Public Function CalculateMD5(filename As String) As String
        Dim checksum = MD5.Create()
        Dim stream = File.OpenRead(filename)
        Dim hash = checksum.ComputeHash(stream)
        Return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant()
    End Function

    Public Function ValidateXmlFile(filename As String) As Boolean
        Dim doc As New XmlDocument()
        Try
            doc.Load(New StreamReader(filename))
            Return True
        Catch ex As Exception
            Return False
        End Try
    End Function
    Public Sub Print(str As String, Optional submitIntoDebugSpool As Boolean = True)
        InformationManager.DisplayMessage(New InformationMessage("BetterExceptionWindow: " & str))
        If submitIntoDebugSpool Then Debug.Print("BetterExceptionWindow: " & str)
    End Sub

    Public Sub ShowToastMessage(str As String)
        MBInformationManager.AddQuickInformation(New Localization.TextObject(str))
    End Sub

    Public Function GetAssembliesData() As List(Of Assembly)
        Dim asm = AppDomain.CurrentDomain.GetAssemblies()
        Dim out As New List(Of Assembly)
        For Each x In asm
            Try
                If Not x.Location.ToLower().Contains("Mount & Blade II Bannerlord".ToLower()) Then
                    Continue For
                End If
                out.Add(x)
            Catch ex As Exception

            End Try
        Next
        Return out
    End Function

    Public Function CheckIsAssemblyLoaded(dllFilename As String) As Boolean
        Dim asm As Assembly() = AppDomain.CurrentDomain.GetAssemblies()
        For Each x In asm
            Try
                If Path.GetFileName(x.Location) = dllFilename Then
                    Return True
                End If
            Catch ex As Exception
            End Try
        Next
        Return False
    End Function
    Public Function GetAssemblyByDll(dllFilename As String) As Assembly
        Dim asm As Assembly() = AppDomain.CurrentDomain.GetAssemblies()
        For Each x In asm
            Try
                If Path.GetFileName(x.Location) = dllFilename Then
                    Return x
                End If
            Catch ex As Exception
            End Try
        Next
        Return Nothing
    End Function
    Public Function GetTypeFromAssembly(ByRef assem As Assembly, typeName As String) As Type
        If assem Is Nothing Then Throw New Exception("assem was nothing!")
        Dim typ = assem.GetType(typeName)
        Return typ
    End Function
    Public Function GetMethodFromType(ByRef type_ As Type, procedureName As String, Optional flag As BindingFlags = BindingFlags.Public) As MethodInfo
        If type_ Is Nothing Then Throw New Exception("type was nothing!")
        Dim method = type_.GetMethod(procedureName, flag)
        Return method
    End Function
    Public Sub Sleep(t As Integer)
        Threading.Thread.Sleep(t)
    End Sub
    Public Function GetBanenrlordProgramDataPath()
        Dim p = SpecialDirectories.AllUsersApplicationData + "\..\..\..\Mount and Blade II Bannerlord\"
        Return Path.GetFullPath(p) + "\"
    End Function
    Public Function ToJson(o As Object)
        Return JsonConvert.SerializeObject(o)
    End Function
    Public Sub MsgBoxBannerlord(title As String, Optional message As String = "",
                                Optional callbackOk As Action = Nothing,
                                Optional callbackCancel As Action = Nothing,
                                Optional okMessage As String = "Accept",
                                Optional cancelMessage As String = "Cancel")
        If callbackOk Is Nothing Then
            InformationManager.ShowInquiry(New InquiryData(
                                           title,
                                           message,
                                           True, False,
                                           okMessage, "",
                                           Sub()

                                           End Sub,
                                           Sub()

                                           End Sub))
            Exit Sub
        End If
        If callbackOk IsNot Nothing And
           callbackCancel Is Nothing Then
            InformationManager.ShowInquiry(New InquiryData(
                                           title,
                                           message,
                                           True, False,
                                           okMessage, "",
                                           Sub()
                                               callbackOk()
                                           End Sub,
                                           Sub()

                                           End Sub))
            Exit Sub
        End If
        InformationManager.ShowInquiry(New InquiryData(
                                           title,
                                           message,
                                           True, True,
                                           okMessage, cancelMessage,
                                           Sub()
                                               callbackOk()
                                           End Sub,
                                           Sub()
                                               callbackCancel()
                                           End Sub))
    End Sub
    ''' <summary>
    ''' bin\Win64_Shipping_Client of a module, or Nothing if it cannot be found.
    ''' ModuleHelper only knows the modules enabled in the launcher (GetModuleFullPath throws KeyNotFoundException
    ''' for the others), so fall back to the physical Modules\&lt;id&gt; folder.
    ''' </summary>
    Public Function GetBinFolderOfModule(modId As String) As String
        Dim info = ModuleHelper.GetModuleInfo(modId)
        Dim moduleDir = If(info IsNot Nothing, info.FolderPath, Path.Combine(BaseDir, "..\..\Modules", modId))
        Dim bin = Path.GetFullPath(Path.Combine(moduleDir, "bin\Win64_Shipping_Client"))
        Return If(Directory.Exists(bin), bin, Nothing)
    End Function

    ''' <summary>Fills a module placeholder in the dnSpy settings, or drops its lines when the module is not installed.</summary>
    Private Function ReplaceModulePlaceholder(xml As String, placeholder As String, modId As String) As String
        Dim bin = GetBinFolderOfModule(modId)
        If bin IsNot Nothing Then Return xml.Replace(placeholder, HttpUtility.HtmlEncode(bin))
        Dim kept = xml.Split({vbCrLf, vbLf}, StringSplitOptions.None).Where(Function(line) Not line.Contains(placeholder))
        Return String.Join(vbCrLf, kept)
    End Function
    Public Function GetListOfBannerlordDllModules() As List(Of String)
        Dim nativeModules = {"Native", "SandBoxCore", "CustomBattle", "StoryMode"}
        Dim modulesPath = Path.GetFullPath(BaseDir & "\..\..\Modules")
        Dim modulesDirectories = Directory.EnumerateDirectories(modulesPath)
        Dim results As New List(Of String)
        For Each x In modulesDirectories
            If nativeModules.Contains(x) Then Continue For
            If Directory.Exists(Path.GetFullPath(x) & "\bin\Win64_Shipping_Client") Then
                Dim files = Directory.EnumerateFiles(Path.GetFullPath(x) & "\bin\Win64_Shipping_Client").Where(Function(y) y.EndsWith("dll"))
                results.AddRange(files)
            End If
            If Directory.Exists(Path.GetFullPath(x) & "\bin\Win64_Shipping_wEditor") Then
                Dim files = Directory.EnumerateFiles(Path.GetFullPath(x) & "\bin\Win64_Shipping_wEditor").Where(Function(y) y.EndsWith("dll"))
                results.AddRange(files)
            End If
        Next
        Dim isSteamWorkshopFolderExists = Directory.Exists(Path.GetFullPath(BaseDir & "/../../../../workshop/content/261550"))
        If IsRunningSteam And isSteamWorkshopFolderExists Then
            Dim modulesInSteamWorkshopDirectory = Directory.GetDirectories(Path.GetFullPath(BaseDir & "/../../../../workshop/content/261550"))
            For Each x In modulesInSteamWorkshopDirectory
                If Directory.Exists(Path.GetFullPath(x) & "\bin\Win64_Shipping_Client") Then
                    Dim files = Directory.EnumerateFiles(Path.GetFullPath(x) & "\bin\Win64_Shipping_Client").Where(Function(y) y.EndsWith("dll"))
                    results.AddRange(files)
                End If
                If Directory.Exists(Path.GetFullPath(x) & "\bin\Win64_Shipping_wEditor") Then
                    Dim files = Directory.EnumerateFiles(Path.GetFullPath(x) & "\bin\Win64_Shipping_wEditor").Where(Function(y) y.EndsWith("dll"))
                    results.AddRange(files)
                End If
            Next
        End If
        Return results
    End Function
    Public Sub WriteNewDnspySettings()
        Dim xml = FileSystem.ReadAllText(Path.GetFullPath(BewDir & "\dnSpy.settings.xml"))
        If Not Directory.Exists(Path.GetFullPath(BewDir & "\temp\")) Then
            Directory.CreateDirectory(Path.GetFullPath(BewDir & "\temp\"))
        End If
        xml = xml.Replace("{BANNERLORD_MAIN_BIN}", HttpUtility.HtmlEncode(Path.GetFullPath(BaseDir)))
        ' Official modules may be disabled in the launcher or not installed (e.g. BirthAndDeath, DedicatedCustomServerHelper).
        xml = ReplaceModulePlaceholder(xml, "{BANNERLORD_MODULE_NATIVE_BIN}", "Native")
        xml = ReplaceModulePlaceholder(xml, "{BANNERLORD_MODULE_DEDICATED_SERVER_BIN}", "DedicatedCustomServerHelper")
        xml = ReplaceModulePlaceholder(xml, "{BANNERLORD_MODULE_BIRTH_AND_DEATH_BIN}", "BirthAndDeath")
        xml = ReplaceModulePlaceholder(xml, "{BANNERLORD_MODULE_CUSTOM_BATTLE_BIN}", "CustomBattle")
        xml = ReplaceModulePlaceholder(xml, "{BANNERLORD_MODULE_SANBOX_BIN}", "Sandbox")
        xml = ReplaceModulePlaceholder(xml, "{BANNERLORD_MODULE_STORY_MODE_BIN}", "StoryMode")

        Dim thirdPartiesDll = GetListOfBannerlordDllModules()
        Dim section = ""
        For Each x In thirdPartiesDll
            section = section & vbNewLine & "<section _=""File"" name=""" & x & """ />"
        Next
        section = section.Replace("&", "&amp;")
        xml = xml.Replace("{THIRD_PARTY_MODULES}", section)

        FileSystem.WriteAllText(Path.GetFullPath(BewDir & "\temp\dnSpy.settings.1.xml"), xml, False)
    End Sub
    ''' <summary>
    ''' Called from the error window's HTML (window.external) and from the MCM menu; both swallow exceptions
    ''' silently, so report failures here instead of "nothing happens".
    ''' </summary>
    Private Sub RunDnspyAction(actionName As String, action As Action)
        Try
            action()
        Catch ex As Exception
            Debug.Print("BetterExceptionWindow: " & actionName & " failed: " & ex.ToString())
            MsgBox(actionName & " failed:" & vbNewLine & vbNewLine & ex.Message, MsgBoxStyle.Exclamation, "BetterExceptionWindow")
        End Try
    End Sub
    Public Sub RestartAndAttachDnspy()
        If DnspyIsBeingInstalled() Then Exit Sub
        RunDnspyAction("Restart with dnSpy", AddressOf RestartAndAttachDnspyCore)
    End Sub
    Public Sub AttachDnspy()
        If DnspyIsBeingInstalled() Then Exit Sub
        RunDnspyAction("Attach dnSpy", AddressOf AttachDnspyCore)
    End Sub
    ''' <summary>dnSpy's files are being replaced during an install/update; starting it now could run a half-installed copy.</summary>
    Private Function DnspyIsBeingInstalled() As Boolean
        If Not DnspyInstaller.IsInstalling Then Return False
        Print("dnSpy is still being installed, please wait until it finishes", False)
        Return True
    End Function
    Private Sub RestartAndAttachDnspyCore()
        WriteNewDnspySettings()
        Dim PsBannerlord As New ProcessStartInfo()
        Dim currentpath = Directory.GetCurrentDirectory()
        PsBannerlord.Arguments = "/C cd """ & currentpath &
                         """ && ping 127.0.0.1 -n 2 && " &
                         "start TaleWorlds.MountAndBlade.Launcher.exe --disablebew " & NoWatchdogArg & " && " &
                         " ping 127.0.0.1 -n 3 && " &
                         """" & Path.GetFullPath(DnspyDir) & "dnSpy.exe"" --process-name TaleWorlds.MountAndBlade.Launcher.exe --settings-file " &
                         """" & Path.GetFullPath(BewTemp & "dnSpy.settings.1.xml") & """"
        PsBannerlord.WindowStyle = ProcessWindowStyle.Hidden
        PsBannerlord.CreateNoWindow = True
        PsBannerlord.FileName = "cmd.exe"
        Process.Start(PsBannerlord)
        KillGame()
    End Sub
    Private Sub AttachDnspyCore()
        WriteNewDnspySettings()
        ' The watchdog is a native debugger; dnSpy cannot attach while it is still attached.
        DisableWatchdog()
        If Not WaitForWatchdogDetached(5000) Then
            Print("Watchdog / native debugger is still attached, dnSpy may fail to attach")
        End If
        Dim PsDnspy As New ProcessStartInfo()
        Dim pid = Process.GetCurrentProcess().Id
        Dim currentpath = Directory.GetCurrentDirectory()
        PsDnspy.Arguments = "/C cd """ & currentpath & """ && " &
                         """" & Path.GetFullPath(DnspyDir) & "dnSpy.exe"" --pid " & pid & " " &
                         "--settings-file """ & Path.GetFullPath(BewTemp & "dnSpy.settings.1.xml") & """"
        PsDnspy.WindowStyle = ProcessWindowStyle.Hidden
        PsDnspy.CreateNoWindow = True
        PsDnspy.FileName = "cmd.exe"
        Process.Start(PsDnspy)
        ' From now on exceptions should stop in dnSpy, not in the BEW window.
        DisableExceptionHandlersForDebugger()
        Print("dnSpy is attaching; BetterExceptionWindow handed exception handling over to the debugger for this session")
    End Sub
    Public Sub KillGame()
        Dim pid = Process.GetCurrentProcess().Id
        Dim proc As Process = Process.GetProcessById(pid)
        proc.Kill()
    End Sub
    ''' <summary>dnSpy (dnSpyEx) is installed in the BEW folder. See DnspyInstaller for version / update info.</summary>
    Public Function IsDnspyAvailable()
        Return DnspyInstaller.IsInstalled()
    End Function
    Private Function GetEncoderInfo(mimeType As String) As ImageCodecInfo
        Dim j As Integer
        Dim encoders As ImageCodecInfo()
        encoders = ImageCodecInfo.GetImageEncoders()
        For j = 0 To encoders.Length
            If encoders(j).MimeType = mimeType Then
                Return encoders(j)
            End If
        Next j
        Return Nothing
    End Function
    Private Sub SaveJPGWithCompressionSetting(image As Image, szFileName As String, lCompression As Long)
        Dim eps As EncoderParameters = New EncoderParameters(1)
        eps.Param(0) = New EncoderParameter(Encoder.Quality, lCompression)
        Dim ici As ImageCodecInfo = GetEncoderInfo("image/jpeg")
        image.Save(szFileName, ici, eps)
    End Sub
    ''' <summary>
    ''' A real JPEG of at most <paramref name="maxWidth"/> pixels wide. The engine writes its screenshots as BMP even
    ''' with a .jpg name, 24 MB at 4K: too big for AI chats, and tools that trust the extension cannot open them.
    ''' </summary>
    Public Sub SaveDownscaledJpeg(source As String, destination As String, maxWidth As Integer)
        Using original = Image.FromFile(source)
            Dim width = Math.Min(original.Width, maxWidth)
            Dim height = CInt(Math.Round(original.Height * (width / CDbl(original.Width))))
            Using scaled As New Bitmap(width, height)
                Using g = Graphics.FromImage(scaled)
                    g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic
                    g.DrawImage(original, 0, 0, width, height)
                End Using
                SaveJPGWithCompressionSetting(scaled, destination, 85L)
            End Using
        End Using
    End Sub
    Public Sub TakeScreenshot(filename As String)
        If Not Directory.Exists(Path.GetFullPath(BewDir & "\temp\")) Then Directory.CreateDirectory(Path.GetFullPath(BewDir & "\temp\"))
        Dim filenameAndPath = BewTemp & "\" & filename & ".jpg"
        Engine.Utilities.TakeScreenshot(filenameAndPath)
        Dim filenameAndPathCompressed = BewTemp & "\" & filename & ".compressed.jpg"
        SaveJPGWithCompressionSetting(Image.FromFile(filenameAndPath), filenameAndPathCompressed, 80L)
    End Sub
    Public Function FileToBase64String(filename As String) As String
        Dim bytes = File.ReadAllBytes(filename)
        Dim strB64Encoded As String = Convert.ToBase64String(bytes)
        Return strB64Encoded
    End Function
    Public Function IsMcmLoaded() As Boolean
        Return CheckIsAssemblyLoaded("MCMv5.dll") Or CheckIsAssemblyLoaded("MCMv5")
    End Function
    'TODO: grab it from xml string
    Public ReadOnly Version As String = "BetterExceptionWindow version " & GetVersionString()
    Public ReadOnly Commit As String = My.Resources.CurrentCommit
    Public ReadOnly DnspyDir As String =
        BewBasePath() & "\bin\Win64_Shipping_Client\dnspy\"
    Public ReadOnly BewDir As String =
        BewBasePath()
    Public ReadOnly BaseDir As String =
        Directory.GetCurrentDirectory()
    Public ReadOnly BewTemp As String =
        BewBasePath() & "\Temp\"
    Public ReadOnly BewBinDir As String =
        BewBasePath() & "\bin\Win64_Shipping_Client\"
    Public ReadOnly BewConfigPath As String =
        BewBasePath() & "\config.json"
    Public ReadOnly BewExceptionDefinitionsPath As String =
        BewBasePath() & "\solutions.json"
    Public ReadOnly DefinitionsDownloadUrl As String =
        "https://raw.githubusercontent.com/admiralnelson/bannerlord-error-detector/master/BetterExceptionWindow/solutions.json"
    ''' <summary>
    ''' True when the game was started with --disablebew ("Restart with dnSpy attached", or F5 from Visual Studio).
    ''' Deliberately not tied to Debugger.IsAttached: dnSpy attaches a few seconds after the launcher starts,
    ''' which can be after this module is loaded.
    ''' </summary>
    Public ReadOnly IsDebuggedByDnspy As Boolean =
        Environment.GetCommandLineArgs().Any(Function(a) String.Equals(a, "--disablebew", StringComparison.OrdinalIgnoreCase))
    Public ReadOnly IsRunningSteam = Environment.GetEnvironmentVariable("SteamEnv")
    Public Function BewBasePath() As String
        Return ModuleHelper.GetModuleFullPath("BetterExceptionWindow")
    End Function
    Public Function GetVersionString() As String
        Return Assembly.GetExecutingAssembly().GetName().Version.ToString()
    End Function

End Module
