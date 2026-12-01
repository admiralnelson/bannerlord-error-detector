Imports BetterExceptionWindow
Imports MCM.Abstractions.FluentBuilder
Imports MCM.Common
Imports TaleWorlds.CampaignSystem
Public Module BewConfigurationUserInterface
    Dim registered = False
    Dim dontshowMessageBox = False
    ReadOnly BewConfigUIVersion = GetAssemblyByDll("BetterExceptionWindowConfigUI.dll").GetName().Version.ToString()
    Private Declare Sub CrashMe Lib "BewNativeCodeCrashTest.dll" ()


    Private Sub ShowRestartMessageBox()
        If dontshowMessageBox Then Exit Sub
        MsgBoxBannerlord("Restart", "Restart Bannerlord to take effect")
    End Sub

    Public Sub BuildUI()
        dontshowMessageBox = True

        If registered Then Exit Sub
        Dim basebuilder = BaseSettingsBuilder _
        .Create(
            "org.calradia.admiralnelson.betterexceptionwindow.ui.config",
            "Better Exception Window")
        If basebuilder Is Nothing Then Exit Sub

        basebuilder _
        .SetFormat("json2") _
        .CreateGroup(
            "Behaviour",
            Function(builder)
                Return builder _
                .AddBool(
                    "AllowInDebugger",
                    "{=AllowInDebugger}Allow In Debugger",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return AllowInDebugger
                    End Function,
                    Sub(o As Boolean)
                        AllowInDebugger = o
                        ShowRestartMessageBox()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=AllowInDebuggerHint}Better Exception Window will trigger when debugger is attached")
                    End Function) _
                .AddBool(
                    "EnableStdoutConsole",
                    "{=EnableStdoutConsole}Enable Stdout/Stdin console",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return EnableStdoutConsole
                    End Function,
                    Sub(o As Boolean)
                        EnableStdoutConsole = o
                        If EnableStdoutConsole Then SpawnConsole()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=EnableStdoutConsoleHint}Checking this will spawn console window. The game engine log (rgl_log) is shown there live.")
                    End Function) _
                .AddBool(
                    "StreamGameLog",
                    "{=StreamGameLog}Stream game engine log live",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return StreamGameLog
                    End Function,
                    Sub(o As Boolean)
                        StreamGameLog = o
                        ShowRestartMessageBox()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=StreamGameLogHint}Capture rgl_log directly from the engine while the game runs, instead of reading the log file after a crash. Also shown live in the console. Restart the game to take effect.")
                    End Function) _
                .AddBool(
                    "CaptureVerboseLog",
                    "{=CaptureVerboseLog}Capture verbose managed log",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return CaptureVerboseLog
                    End Function,
                    Sub(o As Boolean)
                        CaptureVerboseLog = o
                        If CaptureVerboseLog Then InstallManagedTee()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=CaptureVerboseLogHint}Record every Debug.Print from the game and mods at all log levels, including messages the engine does not write to rgl_log. Added to the error report.")
                    End Function) _
                .AddBool(
                    "RecordBreadcrumbs",
                    "{=RecordBreadcrumbs}Record recent campaign and battle events",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return RecordBreadcrumbs
                    End Function,
                    Sub(o As Boolean)
                        RecordBreadcrumbs = o
                        If Not o Then Breadcrumbs.Clear()
                        If o AndAlso Not Breadcrumbs.IsInstalled Then ShowRestartMessageBox()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=RecordBreadcrumbsHint}Keep a short list of the last campaign events, campaign actions, battle events and player actions, shown in the error report to tell which objects were involved. Switching it off stops recording at once; restart the game to remove its hooks completely.")
                    End Function) _
                    .AddBool(
                    "DisableBewButterlibException",
                    "{=DisableBewButterlibException}Disable BewButterlib Exception",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return DisableBewButterlibException
                    End Function,
                    Sub(o As Boolean)
                        DisableBewButterlibException = o
                        ShowRestartMessageBox()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=DisableBewButterlibExceptionHint}Uncheck to restore the old behaviour: the ButterLib exception window first, then the BEW window. Restart the game to take effect.")
                    End Function) _
                    .AddBool(
                    "CatchNative2Managed",
                    "{=EnableNative2Managed}Enable Native code to Managed code exception handler",
                    New ProxyRef(Of Boolean)(
                    Function() As Boolean
                        Return CatchNative2Managed
                    End Function,
                    Sub(o As Boolean)
                        CatchNative2Managed = o
                        ShowRestartMessageBox()
                        SaveSettings()
                    End Sub),
                    Function(boolBuilder)
                        Return boolBuilder _
                               .SetHintText("{=CatchNative2ManagedHint}Puts exception handlers on the calls from native code into managed code. Uncheck this when missions or battles slow down.")
                    End Function)
            End Function) _
           .CreateGroup("Dnspy Debugger",
                Function(builder)
                    Return builder _
                   .AddButton(
                    "InstallDnspy",
                    "{=InstallDnspyLabel}Install / update dnSpy",
                    New ProxyRef(Of Action)(
                        Function() As Action
                            Return Sub()
                                If DnspyInstaller.IsInstalling Then
                                    Print("dnSpy is already being installed, please wait", False)
                                    Exit Sub
                                End If
                                Dim latest = DnspyInstaller.GetLatestRelease() ' user clicked: a short network wait is fine
                                Dim latestText = If(latest IsNot Nothing, latest.Tag, "the latest version")
                                Dim question As String
                                If DnspyInstaller.IsInstalled() Then
                                    Dim update = DnspyInstaller.GetUpdateDescription()
                                    If update Is Nothing Then
                                        If latest Is Nothing Then
                                            Print("Could not reach GitHub to check for dnSpy updates. Installed: " & DnspyInstaller.GetInstalledVersion(), False)
                                        Else
                                            Print("dnSpy " & DnspyInstaller.GetInstalledVersion() & " is up to date", False)
                                        End If
                                        Exit Sub
                                    End If
                                    question = "Update dnSpy (" & update & ")?" &
                                               If(DnspyInstaller.IsLegacyInstall(), vbNewLine & "The original dnSpy is no longer maintained; this installs dnSpyEx, its maintained fork.", "")
                                Else
                                    question = "Do you want to install dnSpy (dnSpyEx " & latestText & ") now?"
                                End If
                                       MsgBoxBannerlord("dnSpy", question,
                                       Sub()
                                           Print("Downloading dnSpy...")
                                           Dim dnspyInstall As New DnspyInstaller
                                           dnspyInstall.Download(
                                               Sub()
                                                   MsgBoxBannerlord("dnSpy", "dnSpy " & DnspyInstaller.GetInstalledVersion() & " is installed.")
                                               End Sub,
                                               Sub(prog As DnspyInstaller.Progress)
                                                   Print($"Downloading...({Math.Round(prog.PercentageDownload)}%) {CInt(prog.TotalDownloadedInByte / 1000)}K/{CInt(prog.SizeInByte / 1000)}K")
                                               End Sub,
                                               Sub(ex As Exception)
                                                   MsgBoxBannerlord("An error occured", $"Installation progress was interrupted. Reason: {ex.Message}")
                                                   Print($"Installation progress was interrupted. Reason: {ex.Message}")
                                               End Sub
                                           )
                                       End Sub,
                                       Sub()

                                       End Sub)
                                   End Sub
                        End Function,
                    Sub(o As Action)

                    End Sub),
                    "{=InstallDnspyButton}Install / update",
                    Function(boolBuilder)
                        Return boolBuilder _
                            .SetHintText("{=InstallDnspyHint}Install dnSpy (dnSpyEx), or update it to the latest release")
                    End Function) _
                    .AddButton(
                    "AttachDnspy",
                    "{=AttachNowLabel}Attach dnSpy now",
                    New ProxyRef(Of Action)(
                        Function() As Action
                            Return Sub()
                                       If Debugger.IsAttached Then
                                           Print("The game is running under debugger already")
                                           Exit Sub
                                       End If
                                       If DnspyInstaller.IsInstalling Then
                                           Print("dnSpy is still being installed, please wait until it finishes", False)
                                           Exit Sub
                                       End If
                                       If IsDnspyAvailable() Then
                                           Print("Please wait... Don't spam this button", False)
                                           AttachDnspy() ' also removes BEW's own handlers (and only BEW's)
                                           Exit Sub
                                       End If
                                       Print("Dnspy is not installed in BetterExceptionWindow", False)
                                   End Sub
                        End Function,
                    Sub(o As Action)

                    End Sub),
                    "{=AttachNowButton}Attach now",
                    Function(boolBuilder)
                        Return boolBuilder _
                            .SetHintText("{=AttachHint}Attach Dnspy debugger now")
                    End Function) _
                    .AddButton(
                    "Restart",
                    "{=RestartDnspyLabel}Restart with dnSpy attached",
                    New ProxyRef(Of Action)(
                        Function() As Action
                            Return Sub()
                                       If Debugger.IsAttached Then
                                           Print("The game is running under debugger already")
                                           Exit Sub
                                       End If
                                       If DnspyInstaller.IsInstalling Then
                                           Print("dnSpy is still being installed, please wait until it finishes", False)
                                           Exit Sub
                                       End If
                                       If IsDnspyAvailable() Then
                                           MsgBoxBannerlord("Warning!", "This will restart your game! Are you sure? Save your game first if neccessary",
                                         Sub()
                                             RestartAndAttachDnspy()
                                         End Sub,
                                         Sub()

                                         End Sub,
                                         "Do as I say!"
                                       )
                                           Exit Sub
                                       End If
                                       Print("Dnspy is not installed in BetterExceptionWindow")
                                   End Sub
                        End Function,
                    Sub(o As Action)

                    End Sub),
                    "{=RestartButton}Restart",
                    Function(boolBuilder)
                        Return boolBuilder _
                            .SetHintText("{=RestartDebuggerHint}Restart the game with debugger attached")
                    End Function)
                End Function) _
        .CreateGroup("Other",
         Function(builder)
             Return builder _
                .AddButton(
                "Crashtest",
                "{=CrashTest}Crash Test: Throw an exception",
                New ProxyRef(Of Action)(
                    Function() As Action
                        Return Sub()
                                   MsgBoxBannerlord("Warning!", "This will crash your game! Are you sure?",
                                Sub()
                                    Throw New Exception("Exception test on UI event")
                                End Sub,
                                Sub()

                                End Sub,
                                "Do as I say!"
                            )
                               End Sub
                    End Function,
                Sub(o As Action)

                End Sub),
                "{=TestItNow}Test it now",
                Function(boolBuilder)
                    Return boolBuilder _
                        .SetHintText("{=TestItNowHint}This will crash your game!")
                End Function) _
                .AddButton(
                "CrashtestCampaignHourly",
                "{=CrashTestHourly}Crash Test: throw on every campaign hour (on/off)",
                New ProxyRef(Of Action)(
                    Function() As Action
                        Return Sub()
                                   If Campaign.Current Is Nothing Then
                                       MsgBoxBannerlord("Crash test", "Start or load a campaign first.")
                                       Exit Sub
                                   End If
                                   If CrashTests.IsHourlyCrashOn Then
                                       CrashTests.SetHourlyCrash(False)
                                       MsgBoxBannerlord("Crash test", "Hourly crash test is OFF.")
                                       Exit Sub
                                   End If
                                   MsgBoxBannerlord("Warning!", "An exception will be thrown on every campaign hour, like a broken mod listener, until you press this button again or type bew.crash_hourly off in the console. Use it to test repeated errors, pausing, ignoring, tainted saves and the emergency save. Do not save over a save you care about.",
                                Sub()
                                    CrashTests.SetHourlyCrash(True)
                                End Sub,
                                Sub()

                                End Sub,
                                "Do as I say!"
                            )
                               End Sub
                    End Function,
                Sub(o As Action)

                End Sub),
                "{=TestItNow}Test it now",
                Function(boolBuilder)
                    Return boolBuilder _
                        .SetHintText("{=TestItNowHint}This will crash your game!")
                End Function) _
                 .AddButton(
                "CrashtestNativeCode",
                "{=CrashTestCode}Crash Test: Throw native code exception",
                New ProxyRef(Of Action)(
                    Function() As Action
                        Return Sub()
                                   MsgBoxBannerlord("Warning!", "This will crash your game! Are you sure?",
                                Sub()
                                    CrashMe()
                                End Sub,
                                Sub()

                                End Sub,
                                "Do as I say!"
                            )
                               End Sub
                    End Function,
                Sub(o As Action)

                End Sub),
                "{=TestItNow}Test it now",
                Function(boolBuilder)
                    Return boolBuilder _
                        .SetHintText("{=TestItNowHint}This will crash your game!")
                End Function) _
                .AddButton(
                    "About",
                    "{=AboutBewLabel}About BetterExceptionWindow",
                    New ProxyRef(Of Action)(
                        Function() As Action
                            Return Sub()
                                       MsgBoxBannerlord("About this program",
                                                     Version & vbNewLine &
                                                    "BetterExceptionWindowConfigUI component version: " & BewConfigUIVersion & vbNewLine & vbNewLine &
                                                    "Git commit: " & Commit & vbNewLine &
                                                    "Source code: https://github.com/admiralnelson/bannerlord-error-detector")
                                   End Sub
                        End Function,
                    Sub(o As Action)

                    End Sub),
                  "{=AboutButton}About...",
                  Function(boolBuilder)
                      Return boolBuilder _
                            .SetHintText("{=AboutHint}About this program.")
                  End Function) _
                  .AddButton(
                    "Feedback",
                    "{=FeedbackLabel}Send anonymous feedback",
                    New ProxyRef(Of Action)(
                        Function() As Action
                            Return Sub()
                                       Process.Start("https://forms.office.com/r/MPSahZmpRt")
                                       Print("Thank you!", False)
                                   End Sub
                        End Function,
                    Sub(o As Action)

                    End Sub),
                  "{=FeedbackButton}Send feedback...",
                  Function(boolBuilder)
                      Return boolBuilder _
                            .SetHintText("{=FeedbackHint}Submit your thoughts and feedback about the current state of Better Exception Window via online survey forms. It takes less than a minute to complete.")
                  End Function)

         End Function) _
        .BuildAsGlobal() _
        .Register()
        registered = True
        dontshowMessageBox = False
    End Sub
End Module