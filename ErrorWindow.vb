Imports System.Collections.Concurrent
Imports System.Drawing
Imports System.Environment
Imports System.IO
Imports System.Net
Imports System.Reflection
Imports System.Runtime.InteropServices
Imports System.Security.Permissions
Imports System.Text
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks
Imports System.Windows.Forms
Imports System.Windows.Forms.LinkLabel
Imports System.Xml
Imports HarmonyLib
Imports Newtonsoft.Json
Imports Newtonsoft.Json.Linq
Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.Core
Imports TaleWorlds.Library
Imports TaleWorlds.Localization
Imports TaleWorlds.MountAndBlade
Imports TaleWorlds.SaveSystem

<PermissionSet(SecurityAction.Demand, Name:="FullTrust")>
<ComVisibleAttribute(True)>
Public Class ErrorWindow
    Public Shared exceptionData As Exception
    ''' <summary>What the game was doing when <see cref="exceptionData"/> was caught.</summary>
    Public Shared Context As ExceptionContext
    ''' <summary>False when swallowing this exception would hand native code a null pointer.</summary>
    Public Shared CanContinue As Boolean = True
    ''' <summary>How many times this same exception (type + top frames) was caught this session, including now.</summary>
    Public Shared OccurrenceCount As Integer = 1
    ''' <summary>Set when the user continues with "ignore this error for the rest of the session".</summary>
    Public Shared SuppressRequested As Boolean = False
    ''' <summary>False for errors that must not be ignored silently for the session (memory corruption).</summary>
    Public Shared CanIgnoreForSession As Boolean = True
    Shared errorCount = 0
    Dim problematicModules = New SortedSet(Of String)
    Dim html = File.ReadAllText(BewBasePath() & "\errorui.htm")
    Dim bAttachedFileNotSavedYet = False

    Private Sub ErrorWindow_Load(sender As Object, e As EventArgs) Handles MyBase.Load
        html = LocaliseTheHtmlPage(html)
        ' Look up the latest dnSpyEx release in the background so the page can offer an update.
        If DnspyInstaller.IsInstalled() Then Task.Run(Sub() DnspyInstaller.GetLatestRelease())

        Me.TopMost = True
        Dim menu As New Windows.Forms.ContextMenu()
        menu.MenuItems.Add("none")
        widget.ContextMenu = menu
        widget.ObjectForScripting = Me
        Dim additionalInfo = ""
        If errorCount > 0 Then
            additionalInfo = "The game has crashed " & errorCount & IIf(errorCount = 1, " time.", " times.")
            additionalInfo = additionalInfo & "<br />"
        End If
        errorCount = errorCount + 1
        If ExceptionRouter.IsCorruptedState(exceptionData) Then
            additionalInfo = additionalInfo & "<b style='color:darkred'>" & New TextObject("{=BewMemoryCorruptionWarning}Warning: the game engine read or wrote invalid memory. Memory may already be corrupt, so attempting to continue can crash the game later or damage the campaign. Do not save over a good save after continuing.").ToString() & "</b><br /><br />"
        End If
        If OccurrenceCount > 1 Then
            additionalInfo = additionalInfo & "<b>" & New TextObject("{=BewRepeatedException}This same error has now happened {COUNT} times this session. Attempting to continue again will most likely hit it again, and every repeat can apply part of the failed game logic once more. To stop the repeats, <a href='#pause-campaign' onclick=""GoToTroubleshootOption('pause-campaign')"">pause the campaign or ignore this error</a> in the troubleshoot section.").SetTextVariable("COUNT", OccurrenceCount).ToString() & "</b><br /><br />"
        End If
        additionalInfo = additionalInfo & IntegrityWarningSlot ' filled when the integrity check is done
        additionalInfo = additionalInfo & GetAdviseOnAttemptContinue()
        If CheckIsAssemblyLoaded("Bannerlord.ButterLib.dll") Then
            html = html.Replace("{butterlibMessage}",
                 New TextObject("{=BewShowButterlib}<a href='#' onclick='window.external.ShowButterlibException()'>Click here</a> to show Butterlib exception.<br /><br />").ToString())
        Else
            html = html.Replace("{butterlibMessage}", "")
        End If
        html = html.Replace("{additionalMessage}", additionalInfo)
        html = html.Replace("{contextPanel}", BuildContextPanel(Context))
        integrityBusyBox = BuildIntegrityBox(Nothing, busy:=True)
        html = html.Replace("{integrityBox}", integrityBusyBox)
        saveAdviceBusy = BuildSaveAdvice(Nothing)
        html = html.Replace("{saveAdvice}", saveAdviceBusy)
        html = html.Replace(EmergencySaveBox, SaveBoxTag(SaveBoxBusyStyle))
        html = html.Replace("{errorString}", exceptionData.Message)
        html = html.Replace("{faultingSource}", exceptionData.Source)
        html = html.Replace("{fullStackString}", exceptionData.StackTrace)
        Dim installedMods = ""
        Dim listOfInstalledMods = GetAssembliesList(False)
        For Each x In listOfInstalledMods
            installedMods = installedMods + x
        Next
        html = html.Replace("{installedMods}", installedMods)
        If exceptionData.InnerException IsNot Nothing Then
            html = html.Replace("{innerException}", exceptionData.InnerException.Message)
            html = html.Replace("{innerFaultingSource}", exceptionData.InnerException.Source)
            html = html.Replace("{innerExceptionCallStack}", exceptionData.InnerException.StackTrace)
        Else
            Dim noInnerExceptionString = New TextObject("{=BewNoInnterException}No inner exception was thrown").ToString()
            html = html.Replace("{innerException}", noInnerExceptionString)
            html = html.Replace("{innerFaultingSource}", "No module")
            html = html.Replace("{innerExceptionCallStack}", noInnerExceptionString)
        End If
        html = html.Replace("{jsonData}", AnalyseModules())
        'wait a bit to gather game log
        Sleep(5 * 1000)
        html = html.Replace("{gameLogs}", GetGameLog())
        html = html.Replace("(logtime)", GetGameLogDateTime())
        html = html.Replace("{jsonHarmony}", GetHarmonyPatches())
        html = html.Replace("{version}", Version)
        html = html.Replace("{commit}", Commit)

        widget.DocumentText = html
        AddHandler widget.Document.ContextMenuShowing, AddressOf WebContextMenuShowing
        AddHandler widget.PreviewKeyDown, AddressOf WebShorcut
        widget.WebBrowserShortcutsEnabled = False
        widget.ScriptErrorsSuppressed = True
        'widget.Document.InvokeScript("AnalyseModule", Nothing)
        PrintExceptionToDebug()
    End Sub

    ''' <summary>The table in the "Impact" section, from the captured <see cref="ExceptionContext"/>.</summary>
    Private Shared Function BuildContextPanel(context As ExceptionContext) As String
        If context Is Nothing Then Return ""
        Dim enc = Function(s As String) WebUtility.HtmlEncode(s)
        Dim rows As New StringBuilder()
        Dim addRow = Sub(label As String, value As String)
                         rows.Append("<tr><td style='border:none; padding-right:10px; vertical-align:top; white-space:nowrap'><b>")
                         rows.Append(enc(label)).Append("</b></td><td style='border:none'>").Append(value).Append("</td></tr>")
                     End Sub

        addRow(New TextObject("{=BewContextImpact}Likely impact").ToString(), enc(ImpactText(context.Impact)))
        addRow(New TextObject("{=BewContextCulprit}Module that threw").ToString(),
               If(context.CulpritModule = "",
                  If(context.PossibleCulprit = "",
                     enc(New TextObject("{=BewContextCulpritNone}not found (only game code on the stack)").ToString()),
                     "<b>" & enc(New TextObject("{=BewContextCulpritTranspiler}possibly {MODS}: only game code is on the stack, but the game method that threw was rewritten by this transpiler").SetTextVariable("MODS", context.PossibleCulprit).ToString()) & "</b>"),
                  "<b>" & enc(context.CulpritModule) & "</b>" &
                  If(context.CulpritAssembly <> context.CulpritModule, " (" & enc(context.CulpritAssembly) & ".dll)", "")))
        If context.InterruptedAction <> "" Then
            addRow(New TextObject("{=BewContextAction}Interrupted campaign action").ToString(), "<code>" & enc(context.InterruptedAction) & "</code>")
        End If
        If context.InterruptedEvent <> "" Then
            addRow(New TextObject("{=BewContextEvent}Interrupted campaign event").ToString(), "<code>" & enc(context.InterruptedEvent & If(context.InterruptedEventArgs = "", "", "(" & context.InterruptedEventArgs & ")")) & "</code>")
        End If
        If context.ThrowingListener <> "" Then
            addRow(New TextObject("{=BewContextThrowingListener}Event listener that threw").ToString(), "<code>" & enc(context.ThrowingListener) & "</code>")
            Dim skipped As String
            If context.SkippedListeners.Count = 0 Then
                skipped = enc(New TextObject("{=BewContextNoSkippedListeners}none: it was the last listener of this event").ToString())
            Else
                Dim list As New StringBuilder(enc(New TextObject("{=BewContextSkippedListenersNote}These listeners of the same event never ran, so their part of the game logic did not happen:").ToString()))
                list.Append("<ol style='margin:0; padding-left:3.5em'>")
                For Each listener In context.SkippedListeners.Take(30)
                    list.Append("<li><code>").Append(enc(listener)).Append("</code></li>")
                Next
                If context.SkippedListeners.Count > 30 Then list.Append("<li>... (").Append(context.SkippedListeners.Count - 30).Append(" more)</li>")
                list.Append("</ol>")
                skipped = list.ToString()
            End If
            addRow(New TextObject("{=BewContextSkippedListeners}Skipped event listeners").ToString(), skipped)
        End If
        If context.PatchedMethods.Count > 0 Then
            Dim list As New StringBuilder(enc(New TextObject("{=BewContextPatchedMethodsNote}Mods changed these game methods on the stack (shown there as Method_PatchN). A transpiler rewrites the method's own code, so an error that seems to come from game code can come from one of these mods:").ToString()))
            list.Append("<ol style='margin:0; padding-left:3.5em'>")
            For Each patched In context.PatchedMethods.Take(20)
                list.Append("<li><code>").Append(enc(patched)).Append("</code></li>")
            Next
            list.Append("</ol>")
            addRow(New TextObject("{=BewContextPatchedMethods}Patched game methods").ToString(), list.ToString())
        End If
        Dim state = If(context.GameState = "", "-", context.GameState)
        If context.GameMenu <> "" Then state &= ", menu " & context.GameMenu
        If context.InPlayerEncounter Then state &= ", encounter"
        If context.IsSaving Then state &= ", saving"
        If Not context.OnMainThread Then state &= ", worker thread"
        addRow(New TextObject("{=BewContextState}Game state").ToString(), "<code>" & enc(state) & "</code>")
        If context.RecentEvents.Count > 0 Then
            Dim list As New StringBuilder("<ol style='margin:0; padding-left:3.5em'>")
            For Each crumb In context.RecentEvents.Take(15)
                list.Append("<li><code>").Append(enc(crumb)).Append("</code></li>")
            Next
            list.Append("</ol>")
            addRow(New TextObject("{=BewContextRecentEvents}Last campaign events (newest first)").ToString(), list.ToString())
        End If

        Return "<table style='border:none'>" & rows.ToString() & "</table>"
    End Function

    Private Const IntegrityWarningSlot As String = "<span id='integrity-warning'></span>"
    Private Const IconBase As String = "http://icons.iconarchive.com/icons/paomedia/small-n-flat/256/"
    Private Const FlashlightGif As String = "https://raw.githubusercontent.com/admiralnelson/bannerlord-error-detector/master/imgs/d5mbp7w-8cfa1771-1632-4206-b381-4ab3fd61e9eb.gif"
    ''' <summary>Markup of the busy box as it is in <see cref="html"/>; replaced by the result so a saved report keeps it.</summary>
    Private integrityBusyBox As String = ""
    ''' <summary>Markup of the waiting save advice in <see cref="html"/>; replaced once the verdict is known.</summary>
    Private saveAdviceBusy As String = ""
    ''' <summary>Opening tag of the emergency save box in errorui.htm, coloured by the save advice.</summary>
    Private Const EmergencySaveBox = "<div class='border-blue' id=""emergency-save"">"
    ''' <summary>Emergency save box while the integrity check runs: yellow, like the XML check while it scans.</summary>
    Private Shared ReadOnly SaveBoxBusyStyle As String = BoxColorStyle("lightgoldenrodyellow")
    ''' <summary>
    ''' Style of a troubleshoot box coloured yellow, green or red: the border follows the background instead of staying
    ''' dark blue. Same colours as SetBoxColor in errorui.htm.
    ''' </summary>
    Private Shared Function BoxColorStyle(background As String) As String
        Dim border As String
        Select Case background
            Case "lightgoldenrodyellow" : border = "darkgoldenrod"
            Case "darkseagreen", "#dff5d8" : border = "darkgreen"
            Case "#f8d7d7" : border = "darkred"
            Case Else : border = ""
        End Select
        Return "background-color:" & background & If(border = "", "", "; border-color:" & border)
    End Function
    Private Shared Function SaveBoxTag(style As String) As String
        Return If(style = "", EmergencySaveBox, EmergencySaveBox.Replace(">", " style='" & style & "'>"))
    End Function
    Private integrityDone As Boolean = False
    ''' <summary>Runs on the window's thread, which is the game thread when the error was caught there.</summary>
    Private WithEvents integrityTimer As New Windows.Forms.Timer With {.Interval = 100}

    ''' <summary>
    ''' Runs the world integrity check once, then swaps the busy box and the warning slot for the result, in the page
    ''' and in <see cref="html"/> (what "Save page" writes).
    ''' </summary>
    Private Sub RunIntegrityCheck()
        If integrityDone Then Exit Sub
        integrityDone = True
        RefreshIntegrity()
    End Sub

    ''' <summary>What the integrity box, the warning, the save advice and the save box style are now in <see cref="html"/>.</summary>
    Private shownIntegrityBox As String = Nothing
    Private shownIntegrityWarning As String = IntegrityWarningSlot
    Private shownSaveAdvice As String = Nothing
    Private shownSaveBoxStyle As String = Nothing

    ''' <summary>
    ''' Runs the integrity check (again, after a fix) and swaps the box, the warning slot, the save advice and the
    ''' emergency save colour for the result, in the page and in <see cref="html"/> (what "Save page" writes).
    ''' </summary>
    Private Sub RefreshIntegrity()
        If shownIntegrityBox Is Nothing Then shownIntegrityBox = integrityBusyBox
        If shownSaveAdvice Is Nothing Then shownSaveAdvice = saveAdviceBusy
        If shownSaveBoxStyle Is Nothing Then shownSaveBoxStyle = SaveBoxBusyStyle
        Try
            Context?.RunIntegrityCheck()
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: integrity check failed: " & ex.Message)
        End Try
        Dim results = Context?.IntegrityResults
        Dim box = BuildIntegrityBox(results, busy:=False)
        Dim brokenStates = If(results?.Sum(Function(r) r.Findings.Count + r.Dropped), 0)
        Dim warning = ""
        If brokenStates > 0 Then
            warning = "<b style='color:darkred'>" & New TextObject("{=BewIntegrityWarning}BEW found {COUNT} possible broken states in the campaign world. See the <a href='#integrity-check' onclick=""GoToTroubleshootOption('integrity-check')"">world integrity check</a> in the troubleshoot section before saving.").SetTextVariable("COUNT", brokenStates).ToString() & "</b><br /><br />"
        End If
        html = html.Replace(shownIntegrityBox, box)
        shownIntegrityBox = box
        Dim warningSpan = "<span id='integrity-warning'>" & warning & "</span>"
        html = html.Replace(shownIntegrityWarning, warningSpan)
        shownIntegrityWarning = warningSpan
        Try
            If Context IsNot Nothing Then Context.SaveAdvice = SaveAdvisor.Evaluate(Context, exceptionData, OccurrenceCount)
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: save advisor failed: " & ex.Message)
        End Try
        Dim advice = If(Context IsNot Nothing AndAlso Context.HasCampaign, BuildSaveAdvice(Context.SaveAdvice), "<div id='save-advice'></div>")
        html = html.Replace(shownSaveAdvice, advice)
        shownSaveAdvice = advice
        ' The whole emergency save box takes the colour of the verdict.
        Dim saveBoxStyle = ""
        If Context IsNot Nothing AndAlso Context.HasCampaign AndAlso Context.SaveAdvice IsNot Nothing Then
            saveBoxStyle = "background-color:" & SaveAdvisor.VerdictBackground(Context.SaveAdvice.Verdict) &
                "; border-color:" & SaveAdvisor.VerdictColor(Context.SaveAdvice.Verdict)
        End If
        html = html.Replace(SaveBoxTag(shownSaveBoxStyle), SaveBoxTag(saveBoxStyle))
        shownSaveBoxStyle = saveBoxStyle
        Try
            Dim saveBox = widget.Document?.GetElementById("emergency-save")
            If saveBox IsNot Nothing Then saveBox.Style = saveBoxStyle
            Dim element = widget.Document?.GetElementById("integrity-check")
            If element IsNot Nothing Then element.OuterHtml = box
            Dim slot = widget.Document?.GetElementById("integrity-warning")
            If slot IsNot Nothing Then slot.InnerHtml = warning
            Dim adviceElement = widget.Document?.GetElementById("save-advice")
            If adviceElement IsNot Nothing Then adviceElement.OuterHtml = advice
            If Context?.SaveAdvice?.Verdict = SaveVerdict.DoNotSave Then
                Dim button = widget.Document?.GetElementById("savegameButton")
                If button IsNot Nothing Then button.InnerText = New TextObject("{=BewForensicSaveButton}Save a forensic copy").ToString()
            End If
        Catch
        End Try
    End Sub

    ''' <summary>The repairs offered in the integrity box; the page's links pass their index to <see cref="ApplyIntegrityFix"/>.</summary>
    Private ReadOnly offeredFixes As New List(Of IntegrityFix)

    ''' <summary>The "fix" link of a finding, or why it cannot be fixed now; nothing when its rule has no repair.</summary>
    Private Sub AppendFixLink(body As StringBuilder, finding As IntegrityFinding)
        Dim fix As IntegrityFix = Nothing
        Dim reason = ""
        Try
            fix = IntegrityFixes.Find(finding)
            If fix IsNot Nothing Then reason = fix.Check()
        Catch ex As Exception
            ExceptionContext.WriteLog("BEW integrity: could not offer a fix for " & finding.ToString() & ": " & ex.Message)
            Exit Sub
        End Try
        If fix Is Nothing Then Exit Sub
        If reason <> "" Then
            body.Append(" <i>(").Append(WebUtility.HtmlEncode(New TextObject("{=BewFixNotNow}cannot be fixed now: {REASON}").SetTextVariable("REASON", reason).ToString())).Append(")</i>")
            Exit Sub
        End If
        offeredFixes.Add(fix)
        body.Append("<br /><a href='#' class='integrity-fix' onclick='ApplyIntegrityFix(").Append(offeredFixes.Count - 1).Append("); return false;'>").
            Append(WebUtility.HtmlEncode(fix.Label)).Append("</a>")
    End Sub

    ''' <summary>
    ''' Called from the page (after the player confirmed): applies the repair of link <paramref name="index"/> and
    ''' returns what was done or why not. The page then calls <see cref="RefreshIntegrityCheck"/>.
    ''' </summary>
    Public Function ApplyIntegrityFix(index As Integer) As String
        If index < 0 OrElse index >= offeredFixes.Count Then Return ""
        Dim failure = ""
        Dim result = IntegrityFixes.Run(offeredFixes(index), failure)
        Return If(result <> "", result, failure)
    End Function

    ''' <summary>Runs the integrity check again (after a fix) and updates the page and the report.</summary>
    Public Sub RefreshIntegrityCheck()
        RefreshIntegrity()
    End Sub

    ''' <summary>
    ''' The "World integrity check" box in the troubleshoot section: yellow with the flashlight while it runs, then red
    ''' (a red finding), yellow (only orange or yellow findings) or green (nothing found).
    ''' </summary>
    Private Function BuildIntegrityBox(results As List(Of IntegrityCheckResult), busy As Boolean) As String
        Dim enc = Function(s As String) WebUtility.HtmlEncode(s)
        offeredFixes.Clear()
        Dim body As New StringBuilder()
        body.Append(enc(New TextObject("{=BewIntegrityTitle}World integrity check").ToString())).Append("<br />")
        body.Append(enc(New TextObject("{=BewIntegrityDescription}When this error appeared, BEW checked the campaign world for known broken states. Saving keeps a broken state in the save, and the errors it causes come back after loading.").ToString())).Append("<br /><br />")
        Dim color As String, icon As String
        If busy Then
            color = "lightgoldenrodyellow"
            icon = FlashlightGif
            body.Append(enc(New TextObject("{=BewIntegrityBusy}Checking the campaign world...").ToString()))
        ElseIf results Is Nothing Then
            color = ""
            icon = IconBase & "sign-info-icon.png"
            If Context IsNot Nothing AndAlso Context.HasCampaign AndAlso Not Context.OnMainThread Then
                ' Party AI runs in parallel on worker threads; the campaign is not safe to read from there, so the
                ' check (and its fixes) can only run from the console once the game thread is back.
                color = "lightgoldenrodyellow"
                icon = IconBase & "sign-warning-icon.png"
                body.Append(enc(New TextObject("{=BewIntegrityNotRunWorker}Not run: this error happened on a worker thread (party AI runs in parallel), where reading the campaign is not safe. This does not mean the world is fine. Choose Attempt to continue, then open the console (Alt + ~) and run bew.integrity_check; bew.integrity_fix repairs what BEW can.").ToString()))
            Else
                body.Append(enc(New TextObject("{=BewIntegrityNotRun}Not run: there is no campaign, or the error happened outside the game thread.").ToString()))
            End If
        Else
            Dim findings = IntegrityCheck.SortedFindings(results)
            Dim dropped = results.Sum(Function(r) r.Dropped)
            Dim ms = results.Sum(Function(r) r.Milliseconds).ToString("0.0")
            If findings.Count = 0 Then
                color = "#dff5d8"
                icon = IconBase & "sign-check-icon.png"
                body.Append(enc(New TextObject("{=BewIntegrityClean}No known broken state found ({COUNT} checks, {MS} ms).").
                    SetTextVariable("COUNT", results.Count).SetTextVariable("MS", ms).ToString()))
            Else
                Dim worst = findings(0).Severity
                color = If(worst = IntegritySeverity.Red, "#f8d7d7", "lightgoldenrodyellow")
                icon = IconBase & If(worst = IntegritySeverity.Red, "sign-error-icon.png", "sign-warning-icon.png")
                body.Append("<b style='color:darkred'>").Append(enc(New TextObject("{=BewIntegrityFound}{COUNT} possible broken states found ({CHECKS} checks, {MS} ms):").
                    SetTextVariable("COUNT", findings.Count + dropped).SetTextVariable("CHECKS", results.Count).SetTextVariable("MS", ms).ToString())).Append("</b>")
                body.Append("<ul style='margin:0; padding-left:2em'>")
                For Each finding In findings
                    Dim textColor = If(finding.Severity = IntegritySeverity.Red, "darkred", If(finding.Severity = IntegritySeverity.Orange, "#c05000", "#806000"))
                    body.Append("<li><b style='color:").Append(textColor).Append("'>").Append(enc(finding.RuleId & " " & finding.Title)).Append("</b>: <code>").
                        Append(enc(finding.Subject)).Append("</code>")
                    If Not String.IsNullOrEmpty(finding.Detail) Then body.Append(" - ").Append(enc(finding.Detail))
                    If finding.Involved Then body.Append(" <i>(").Append(enc(New TextObject("{=BewIntegrityInvolved}in the last campaign events: probably left broken by this error").ToString())).Append(")</i>")
                    AppendFixLink(body, finding)
                    body.Append("</li>")
                Next
                If dropped > 0 Then body.Append("<li>... (").Append(dropped).Append(" more)</li>")
                body.Append("</ul>")
            End If
            For Each result In results.Where(Function(r) r.Failure <> "")
                body.Append("<br />").Append(enc(New TextObject("{=BewIntegrityCheckFailed}Check {NAME} did not finish: {REASON}").
                    SetTextVariable("NAME", result.Name).SetTextVariable("REASON", result.Failure).ToString()))
            Next
        End If
        ' Repairs the player applied: kept in the saved report, so whoever reads it knows the save was changed.
        Dim applied = IntegrityFixes.Applied
        If Not busy AndAlso applied.Count > 0 Then
            body.Append("<div id='integrity-fixes' style='margin-top:6px'><b>").
                Append(enc(New TextObject("{=BewFixAppliedTitle}Fixed by the player in this session:").ToString())).Append("</b>")
            body.Append("<ul style='margin:0; padding-left:2em'>")
            For Each record In applied
                body.Append("<li>").Append(enc(record.Time.ToString("HH:mm:ss"))).Append(" <b>").Append(enc(record.RuleId)).Append("</b> <code>").
                    Append(enc(record.Subject)).Append("</code>: ").Append(enc(record.Result)).Append("</li>")
            Next
            body.Append("</ul></div>")
        End If
        Return "<div class='border-blue' id='integrity-check'" & If(color = "", "", " style='" & BoxColorStyle(color) & "'") & ">" &
            "<img src='" & icon & "' width='48' /><div class='troubleshoot-desc'>" & body.ToString() & "</div></div>"
    End Function

    ''' <summary>
    ''' The verdict of the emergency save advisor, under the emergency save description: a coloured bar with the
    ''' verdict, the suggestion and one line per reason. Nothing yet = waiting for the integrity check.
    ''' </summary>
    Private Shared Function BuildSaveAdvice(advice As SaveAdvice) As String
        Dim enc = Function(s As String) WebUtility.HtmlEncode(s)
        If advice Is Nothing Then
            Return "<div id='save-advice' style='margin-top:6px'><img src='" & FlashlightGif & "' style='vertical-align:middle; float:none' /> <i>" &
                enc(New TextObject("{=BewAdviceWaiting}Save advice: waiting for the world integrity check...").ToString()) & "</i></div>"
        End If
        Dim color = SaveAdvisor.VerdictColor(advice.Verdict)
        Dim body As New StringBuilder()
        body.Append("<div id='save-advice' style='margin-top:6px'>")
        body.Append("<b>").Append(enc(New TextObject("{=BewAdviceTitle}Save advice:").ToString())).Append(" <span style='color:").Append(color).Append("'>").
            Append(enc(SaveAdvisor.VerdictText(advice.Verdict))).Append("</span></b><br />")
        body.Append(enc(SaveAdvisor.SuggestionText(advice.Verdict)))
        If advice.Reasons.Count > 0 Then
            body.Append("<ul style='margin:0; padding-left:2em'>")
            For Each reason In advice.Reasons
                body.Append("<li>").Append(enc(reason)).Append("</li>")
            Next
            body.Append("</ul>")
        End If
        body.Append("</div>")
        Return body.ToString()
    End Function

    Private Shared Function ImpactText(impact As ImpactKind) As String
        Select Case impact
            Case ImpactKind.UserInterface
                Return New TextObject("{=BewImpactUserInterface}Interface only: the campaign world is probably untouched.").ToString()
            Case ImpactKind.WorldChange
                Return New TextObject("{=BewImpactWorldChange}A campaign action or event was interrupted: the world may be half-changed. Continuing and saving can keep that broken state.").ToString()
            Case ImpactKind.Mission
                Return New TextObject("{=BewImpactMission}Battle or mission: the campaign side of the battle may be affected.").ToString()
            Case ImpactKind.DuringSave
                Return New TextObject("{=BewImpactDuringSave}While saving: saving again will most likely fail the same way.").ToString()
            Case ImpactKind.DuringLoad
                Return New TextObject("{=BewImpactDuringLoad}While loading: the campaign may be only partly initialised. Do not save it.").ToString()
            Case ImpactKind.ModuleLoad
                Return New TextObject("{=BewImpactModuleLoad}While modules were loading: no game was running yet.").ToString()
            Case Else
                Return New TextObject("{=BewImpactUnknown}Unknown.").ToString()
        End Select
    End Function

    Private Function LocaliseTheHtmlPage(html As String) As String
        Dim xml = File.ReadAllText(BewBasePath() & "\ModuleData\Languages\str_EN.xml")
        Dim doc As New XmlDocument()
        doc.LoadXml(xml)

        Dim nodeList As XmlNodeList = doc.SelectNodes("//string[starts-with(@id, 'htmlXX')]")

        For Each node As XmlNode In nodeList
            Dim localisedId = node.Attributes("id").Value
            Dim localisedString = node.Attributes("text").Value
            Dim curlyBracket = "{" & localisedId & "}"
            Dim localisedText = New TextObject("{=" & localisedId & "}" & localisedString)
            html = html.Replace(curlyBracket, localisedText.ToString())
        Next

        nodeList = doc.SelectNodes("//string[starts-with(@id, 'javascriptXX')]")

        For Each node As XmlNode In nodeList
            Dim localisedId = node.Attributes("id").Value
            Dim localisedString = node.Attributes("text").Value
            Dim curlyBracket = "{" & localisedId & "}"
            Dim localisedText = New TextObject("{=" & localisedId & "}" & localisedString)
            html = html.Replace(curlyBracket, localisedText.ToString())
        Next

        Return html
    End Function

    Public Function GetAdviseOnAttemptContinue()
        If Not File.Exists(BewBasePath() & "\solutions.json") Then
            Print("Error loading solutions.json to explain the current crash")
            Return ""
        End If
        Try
            Dim text = File.ReadAllText(BewBasePath() & "\solutions.json")
            Dim entries = JArray.Parse(text)
            Dim haystack = BuildExceptionHaystack(exceptionData)
            ' An entry matches when ALL of its keywords appear somewhere in the exception chain
            ' (type names, messages, stack traces).
            '   "Priority" (optional, default 0): higher is shown first; ties keep file order.
            '   "Fallback" (optional, default false): only shown when no other entry with Priority >= 0 matched.
            '   Negative priority = side note (e.g. "you may try to continue"): shown last, never hides a fallback.
            Dim matched As New List(Of Tuple(Of Integer, Integer, Boolean, String)) ' priority, index, fallback, reason
            Dim index = 0
            For Each entry In entries
                index += 1
                Dim keywords = entry("Keywords")
                Dim reason = entry("Reason")?.ToString()
                If keywords Is Nothing OrElse String.IsNullOrEmpty(reason) Then Continue For
                Dim words = keywords.Select(Function(k) k.ToString()).Where(Function(k) k <> "").ToList()
                If words.Count = 0 OrElse Not words.All(Function(k) haystack.Contains(k)) Then Continue For
                Dim priority = 0
                Dim priorityToken = entry("Priority")
                If priorityToken IsNot Nothing AndAlso priorityToken.Type = JTokenType.Integer Then priority = CInt(priorityToken)
                Dim fallbackToken = entry("Fallback")
                Dim isFallback = fallbackToken IsNot Nothing AndAlso fallbackToken.Type = JTokenType.Boolean AndAlso CBool(fallbackToken)
                matched.Add(Tuple.Create(priority, index, isFallback, reason))
            Next
            Dim hasSpecific = matched.Any(Function(m) Not m.Item3 AndAlso m.Item1 >= 0)
            Dim reasons = matched.Where(Function(m) Not (hasSpecific AndAlso m.Item3)) _
                                 .OrderByDescending(Function(m) m.Item1).ThenBy(Function(m) m.Item2) _
                                 .Select(Function(m) m.Item4).Distinct().ToList()
            Return String.Join("<br /><br />", reasons)
        Catch ex As Exception
            Print("Error parsing solution.json (ignore this error)")
        End Try
        Return ""
    End Function

    ''' <summary>Type name + message + stack trace of the exception and everything nested inside it.</summary>
    Private Shared Function BuildExceptionHaystack(root As Exception) As String
        Dim sb As New StringBuilder()
        Dim pending As New Stack(Of Exception)
        Dim seen As New HashSet(Of Exception)
        If root IsNot Nothing Then pending.Push(root)
        While pending.Count > 0
            Dim ex = pending.Pop()
            If ex Is Nothing OrElse Not seen.Add(ex) Then Continue While
            sb.AppendLine(ex.GetType().FullName)
            sb.AppendLine(ex.Message)
            sb.AppendLine(ex.StackTrace)
            If ex.InnerException IsNot Nothing Then pending.Push(ex.InnerException)
            ' The useful detail ("Could not load file or assembly X") lives in these:
            Dim typeLoad = TryCast(ex, ReflectionTypeLoadException)
            If typeLoad IsNot Nothing AndAlso typeLoad.LoaderExceptions IsNot Nothing Then
                For Each inner In typeLoad.LoaderExceptions
                    pending.Push(inner)
                Next
            End If
            Dim aggregate = TryCast(ex, AggregateException)
            If aggregate IsNot Nothing Then
                For Each inner In aggregate.InnerExceptions
                    pending.Push(inner)
                Next
            End If
        End While
        Return sb.ToString()
    End Function
    Public Sub ShowButterlibException()
        'HtmlBuilder.BuildAndShow(new CrashReport(__exception))
        Me.TopMost = False
        Dim butterlibAsm = GetAssemblyByDll("Bannerlord.ButterLib.dll")
        If IsNothing(butterlibAsm) Then Exit Sub
        Dim BannerlordButterLibExceptionHandler = GetTypeFromAssembly(butterlibAsm, "Bannerlord.ButterLib.ExceptionHandler.ExceptionReporter")
        If IsNothing(BannerlordButterLibExceptionHandler) Then Exit Sub
        Dim Show = BannerlordButterLibExceptionHandler.GetMethod("Show", BindingFlags.Static Or BindingFlags.Public)
        If IsNothing(Show) Then Exit Sub
        Show.Invoke(Nothing, New Object() {exceptionData})
    End Sub
    Private Sub PrintExceptionToDebug()
        Debug.Print("Better exception window unhandled exception: " & exceptionData.Message)
        Debug.Print(exceptionData.StackTrace)
        If Not IsNothing(exceptionData.InnerException) Then
            Debug.Print("Inner exception: " & exceptionData.InnerException.Message)
            Debug.Print(exceptionData.InnerException.StackTrace)
        End If
    End Sub
    Private Sub WebContextMenuShowing(ByVal sender As Object, ByVal e As HtmlElementEventArgs)
        'disables context menu
        widgetMenu.Show(widget, e.MousePosition)
        'Me.widget.ContextMenuStrip.Show(Cursor.Position)
        e.ReturnValue = False
    End Sub
    Private Sub WebShorcut(ByVal sender As Object, ByVal e As PreviewKeyDownEventArgs)
        If e.Modifiers = Keys.Control And e.KeyCode = Keys.C Then
            widget.Document.ExecCommand("Copy", False, Nothing)
        End If
        If e.Modifiers = Keys.Control And e.KeyCode = Keys.P Then
            widget.Document.InvokeScript("window.print", Nothing)
        End If
        If e.Modifiers = Keys.Control And e.KeyCode = Keys.A Then
            widget.Document.ExecCommand("SelectAll", False, Nothing)
        End If
    End Sub
    Public Function Screenshot()
        TakeScreenshot("temporary")
        screenshotAttached = True
        Dim b64image = FileToBase64String(BewTemp & "\temporary.compressed.jpg")
        html = html.Replace("{screenshotBase64}", b64image)
        bAttachedFileNotSavedYet = True
        Return "file://" & BewTemp & "/temporary.compressed.jpg"
    End Function
    Public Function AttachSavegame()
        Dim savegamePath = GetFolderPath(SpecialFolder.MyDocuments) & "\Mount and Blade II Bannerlord\Game Saves\"
        If Not Directory.Exists(savegamePath) Then Return False
        Dim savegameFile = New DirectoryInfo(savegamePath).EnumerateFiles() _
                                                     .Where(Function(x)
                                                                Dim reg = New Regex(".*\.sav")
                                                                Return reg.Match(x.Name).Success
                                                            End Function) _
                                                     .OrderByDescending(Function(x)
                                                                            Return x.LastWriteTimeUtc
                                                                        End Function) _
                                                     .FirstOrDefault()
        If Not IsNothing(savegameFile) Then
            Dim base64savegame = FileToBase64String(savegameFile.FullName)
            html = html.Replace("{saveGameBase64}", base64savegame)
            html = html.Replace("{saveGameFileName}", savegameFile.Name)
        End If
        bAttachedFileNotSavedYet = True
        Return savegameFile.Name
    End Function
    Public Function Save()
        RunIntegrityCheck() ' a saved report must have the result, not the busy box
        'Dim filename = Str(DateTime.Now.ToFileTimeUtc()) + ".htm"
        Dim fileDialog As New SaveFileDialog()
        fileDialog.Filter = "HTML (*.htm)|*.htm|All files (*.*)|*.*"
        If fileDialog.ShowDialog() = DialogResult.OK AndAlso fileDialog.FileName <> "" Then
            Dim filename = fileDialog.FileName
            File.WriteAllText(filename, html)
            bAttachedFileNotSavedYet = False
            Return filename
        End If
        Return Nothing
    End Function
    ''' <summary>
    ''' "Ask an AI": puts the question with this error's context on the clipboard. Returns its length, or -1 when it
    ''' could not be copied. Runs the integrity check first so its findings and the save advice are in it.
    ''' </summary>
    Public Function CopyAiReport() As Integer
        Try
            RunIntegrityCheck()
            Dim text = AiReport.Build(exceptionData, Context, OccurrenceCount, GetAdviseOnAttemptContinue(), AiReport.ClipboardBudget, XmlCheckForAi())
            Clipboard.SetDataObject(text.Replace(vbLf, vbCrLf), True, 5, 100) ' retries while another program holds the clipboard
            ExceptionContext.WriteLog("BetterExceptionWindow: ai report copied (" & text.Length & " characters)")
            Return text.Length
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: could not copy the ai report: " & ex.Message)
            Return -1
        End Try
    End Function
    ''' <summary>"Ask an AI", optional second paste: the game screenshot as an image on the clipboard.</summary>
    Public Function CopyAiScreenshot() As Boolean
        Try
            Using image As New Bitmap(EnsureScreenshot())
                Clipboard.SetDataObject(New DataObject(DataFormats.Bitmap, image), True, 5, 100)
            End Using
            Return True
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: could not copy the screenshot: " & ex.Message)
            Return False
        End Try
    End Function
    ''' <summary>Path of the screenshot attached to the report, or a new one (taken once) for the AI report.</summary>
    Private Function EnsureScreenshot() As String
        Dim path = BewTemp & "\ai.screenshot.jpg"
        If aiScreenshotTaken AndAlso File.Exists(path) Then Return path
        Dim raw = BewTemp & "\temporary.jpg" ' the screenshot attached to the report, if any
        If Not screenshotAttached Then
            TakeScreenshot("ai")
            raw = BewTemp & "\ai.jpg"
        End If
        SaveDownscaledJpeg(raw, path, 1920)
        aiScreenshotTaken = True
        Return path
    End Function
    ''' <summary>
    ''' "Ask an AI agent": saves the bundle folder and puts the request for the agent on the clipboard. Returns the
    ''' folder, or "" when it could not be written.
    ''' </summary>
    Public Function PrepareAiAgent(isDeveloper As Boolean, developerModule As String) As String
        Try
            RunIntegrityCheck()
            Dim screenshot = ""
            Try
                screenshot = EnsureScreenshot()
            Catch ex As Exception
                ExceptionContext.WriteLog("BetterExceptionWindow: no screenshot for the ai bundle: " & ex.Message)
            End Try
            Dim devModule = If(isDeveloper, If(developerModule, ""), "")
            AiDeveloperMode = isDeveloper
            If isDeveloper Then AiDeveloperModule = devModule
            SaveSettings()
            aiBundleFolder = AiReport.WriteBundle(exceptionData, Context, OccurrenceCount, GetAdviseOnAttemptContinue(), screenshot, devModule, XmlCheckForAi())
            aiBundleModule = devModule
            ExceptionContext.WriteLog("BetterExceptionWindow: ai bundle written to " & aiBundleFolder)
            CopyAiAgentRequest()
            Return aiBundleFolder
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: could not write the ai bundle: " & ex.Message)
            Return ""
        End Try
    End Function
    ''' <summary>
    ''' For the "I'm developing a mod" option, as JSON: checked (last choice, or source of a mod on the stack found on
    ''' this machine), the selected mod and the mods to offer with their source folder ("" when not found).
    ''' </summary>
    Public Function GetAiDevDefaults() As String
        Try
            Dim candidates = AiReport.DeveloperCandidates(exceptionData, Context)
            Dim detected = candidates.FirstOrDefault(Function(c) c.Value <> "")
            Dim selected = If(detected.Key, "")
            If selected = "" AndAlso candidates.Any(Function(c) c.Key = AiDeveloperModule) Then selected = AiDeveloperModule
            Return JsonConvert.SerializeObject(New With {
                .checked = AiDeveloperMode OrElse detected.Key IsNot Nothing,
                .selected = selected,
                .mods = candidates.Select(Function(c) New With {.id = c.Key, .source = c.Value}).ToList()})
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: could not list mods for the ai agent: " & ex.Message)
            Return "{""checked"":false,""selected"":"""",""mods"":[]}"
        End Try
    End Function
    Public Sub OpenAiBundleFolder()
        Try
            If aiBundleFolder <> "" Then Process.Start("explorer.exe", """" & aiBundleFolder & """")
        Catch
        End Try
    End Sub
    ''' <summary>Copies the request for the last saved AI agent folder to the clipboard (again).</summary>
    Public Function CopyAiAgentRequest() As Boolean
        If aiBundleFolder = "" Then Return False
        Try
            Clipboard.SetDataObject(AiReport.AgentRequest(aiBundleFolder, aiBundleModule), True, 5, 100)
            Return True
        Catch ex As Exception
            ExceptionContext.WriteLog("BetterExceptionWindow: could not copy the ai agent request: " & ex.Message)
            Return False
        End Try
    End Function
    Private aiBundleFolder As String = ""
    Private aiBundleModule As String = ""
    Private screenshotAttached As Boolean = False
    Private aiScreenshotTaken As Boolean = False
    Public Function CanAttemptToContinue() As Boolean
        Return CanContinue
    End Function
    ''' <summary>
    ''' True during a battle or other mission. Campaign time only advances on the map (MapState.OnMapModeTick), so
    ''' pausing the campaign does nothing there.
    ''' </summary>
    Public Function IsInMission() As Boolean
        Return Mission.Current IsNot Nothing
    End Function
    Public Function CanIgnoreThisForSession() As Boolean
        Return CanIgnoreForSession
    End Function
    Public Sub SuppressAndContinue()
        If Not CanContinue OrElse Not CanIgnoreForSession Then Exit Sub
        SuppressRequested = True
        AttemptToContinue()
    End Sub
    ''' <summary>
    ''' Pauses the campaign before continuing. Hourly and daily campaign events re-run their handlers until the one
    ''' that throws succeeds, so with time running a repeating error keeps re-applying their effects.
    ''' </summary>
    Public Sub StopTimeAndContinue()
        If Not CanContinue Then Exit Sub
        Try
            Dim current = Campaign.Current
            If current IsNot Nothing Then
                Dim before = current.TimeControlMode
                current.TimeControlMode = CampaignTimeControlMode.Stop
                ExceptionContext.WriteLog("BetterExceptionWindow: pause campaign: time " & before.ToString() & " -> " & current.TimeControlMode.ToString() &
                         If(current.TimeControlModeLock, " (time control is locked by the game)", ""))
            End If
        Catch ex As Exception
            Console.WriteLine("BetterExceptionWindow: could not stop campaign time: " & ex.Message)
        End Try
        AttemptToContinue()
    End Sub
    Public Sub AttemptToContinue()
        If Not CanContinue Then Exit Sub
        Me.DialogResult = DialogResult.Retry
        ShowToastMessage("Better Exception Window WARNING: User attempted to continue program execution despite unhandled exception! This may (or may not) trigger unwanted side effect.")
        Close()
    End Sub
    Public Function DumpMemory(fullMemory As Boolean) As Integer
        Dim fileDialog As New SaveFileDialog()
        fileDialog.Filter = "Memory Dump (*.dmp)|*.dmp|All files (*.*)|*.*"
        If fileDialog.ShowDialog() = DialogResult.OK AndAlso fileDialog.FileName <> "" Then
            Dim filename = fileDialog.FileName
            If DumpFile(filename, fullMemory) Then
                Return 0
            Else
                Return 1
            End If
        End If
        Return 2
    End Function
    Public Function IsPageModified() As Boolean
        Return bAttachedFileNotSavedYet
    End Function
    Public Sub CloseProgram()
        KillGame()
    End Sub

    Public Sub OpenConfig()
        Try
            Dim p = Path.GetFullPath(BewBasePath() & "\config.json")
            Process.Start(p)
        Catch ex As Exception

        End Try
    End Sub
    Public Function IsRunningBannerlord()
        Return True
    End Function
    Public Sub OpenFile(s As String)
        Process.Start(s)
    End Sub
    Public Sub OpenPath(s As String)
        Dim p = Path.GetDirectoryName(s)
        Process.Start(p)
    End Sub
    Private Function GetGameLog()
        Dim log As String
        If IsEngineStreamActive Then
            log = GetEngineLog()
        Else
            log = ReadRglLogFile()
        End If
        If CaptureVerboseLog Then
            Dim managed = GetManagedLog()
            If managed <> "" Then
                log &= vbNewLine & "===== Managed debug output (all log levels) =====" & vbNewLine & managed
            End If
        End If
        Return WebUtility.HtmlEncode(log) ' rendered inside <pre>; the log contains "<###...>" lines
    End Function
    Private Function FindRglLogFile() As FileInfo
        ' Prefer this process' own log; fall back to the most recently written one.
        Dim own As New FileInfo(CurrentRglLogPath())
        If own.Exists Then Return own
        Dim dataPath = GetBanenrlordProgramDataPath() + "\logs\"
        Dim reg = New Regex("^rgl_log_([0-9])*\.txt$")
        Return New DirectoryInfo(dataPath).EnumerateFiles() _
                                          .Where(Function(x) reg.IsMatch(x.Name)) _
                                          .OrderByDescending(Function(x) x.LastWriteTimeUtc) _
                                          .FirstOrDefault()
    End Function
    Private Function ReadRglLogFile() As String
        Dim logFile = FindRglLogFile()
        If logFile Is Nothing Then Return ""
        Using filestrm As New FileStream(logFile.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
              txtreader As New StreamReader(filestrm)
            Return txtreader.ReadToEnd()
        End Using
    End Function
    Private Class HarmonyPatchInformation
        Public Finalisers As List(Of Patch)
        Public Prefixes As List(Of Patch)
        Public Postfixes As List(Of Patch)
        Public Transpilers As List(Of Patch)
    End Class
    Private Function GetHarmonyPatches()
        Dim patches = Harmony.GetAllPatchedMethods()
        Dim listOfPatches As New Dictionary(Of String, HarmonyPatchInformation)
        For Each p In patches
            Dim patch = Harmony.GetPatchInfo(p)
            Dim patchInfo As New HarmonyPatchInformation
            With patchInfo
                .Finalisers = patch.Finalizers.ToList()
                .Postfixes = patch.Postfixes.ToList()
                .Prefixes = patch.Prefixes.ToList()
                .Transpilers = patch.Transpilers.ToList()
            End With
            listOfPatches(p.FullDescription()) = patchInfo
        Next
        Return JsonConvert.SerializeObject(listOfPatches)
    End Function
    Private Function GetGameLogDateTime()
        Dim biggestFile = FindRglLogFile()
        If biggestFile IsNot Nothing Then
            Return biggestFile.LastWriteTime.ToString("yyyy-MM-dd HH:mm : ss 'GMT'z")
        End If
        Return ""
    End Function
    Private Function GetModulePathFromAssembly(dll As Assembly) As String
        Dim location = dll.Location
        location = Path.GetDirectoryName(location)
        Dim realLocation = Path.GetFullPath(location + "\..\..\")
        Return realLocation
    End Function

    Private Function ReadXmlAsJson(path As String) As Object
        Dim data = File.ReadAllText(path)
        Dim xmldata As New XmlDocument()
        xmldata.LoadXml(data)
        Return JsonConvert.DeserializeObject(JsonConvert.SerializeXmlNode(xmldata))
    End Function

    Private Sub AddXMLDiagResult(filename As String, filepath As String, Optional errorStr As String = "")
        If errorStr <> "" Then
            widget.Document.InvokeScript("addXMLDiagResult", New String() {filename, filepath, errorStr})
        Else
            widget.Document.InvokeScript("addXMLDiagResult", New String() {filename, filepath})
        End If
    End Sub

    Private Function GetAssembliesList(searchAlsoInGameBins As Boolean) As List(Of String)
        Dim dlls = Process.GetCurrentProcess().Modules
        Dim out As New List(Of String)
        For Each dll As ProcessModule In dlls
            Try
                Dim asm = AssemblyName.GetAssemblyName(dll.FileName)
                Dim version = asm.Version
                Dim name = asm.Name
                Dim location = dll.FileName
                Dim link = location.Replace("\", "\\")
                Dim li = $"Managed Assembly {name}, version: {version}. Location: <a href='#' onclick='window.external.OpenPath(""{link}"")'>{location}</a>"
                Dim output = ""
                output = $"<li class='taleworlds_ul'>{li}</li>" & vbNewLine
                out.Add(output)
            Catch ex As BadImageFormatException
                Dim name = Path.GetFileNameWithoutExtension(dll.ModuleName)
                Dim location = dll.FileName
                Dim link = location.Replace("\", "\\")
                Dim li = $"Native Code {name}. Location: <a href='#' onclick='window.external.OpenPath(""{link}"")'>{location}</a>"
                Dim output = ""
                output = $"<li class='taleworlds_ul'>{li}</li>" & vbNewLine
                out.Add(output)
            End Try
        Next
        Dim appdomainDlls = AppDomain.CurrentDomain.GetAssemblies()
        For Each dll In appdomainDlls
            Try
                Dim name = dll.GetName().Name
                Dim assmeblyVer = dll.GetName().Version
                Dim location = dll.Location
                Dim link = dll.Location.Replace("\", "\\")
                Dim version = assmeblyVer
                Dim li = $"Assembly {name}, version: {version}. Location: <a href='#' onclick='window.external.OpenPath(""{link}"")'>{location}</a>"
                Dim output = ""
                If name.StartsWith("TaleWorlds") Or
                    name.StartsWith("SandBox") Or
                    name.StartsWith("StoryMode") Or
                    name.StartsWith("Steamworks") Then
                    output = $"<li class='taleworlds_ul'>{li}</li>" & vbNewLine
                Else
                    output = $"<li>{li}</li>" & vbNewLine
                End If
                out.Add(output)
            Catch ex As Exception

            End Try
        Next
        Return out
    End Function

    Public Sub DisableProblematicModules()
        Dim myDocument = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        Dim xmlPath = myDocument + "\Mount and Blade II Bannerlord\Configs\LauncherData.xml"
        Dim loadedModuleJSON = ReadXmlAsJson(xmlPath)
        Debug.Print(JsonConvert.SerializeObject(loadedModuleJSON))
        Dim nativeModules = {"Native", "SandBoxCore", "CustomBattle", "StoryMode"}
        Dim modulesString = ""
        For Each x In problematicModules
            modulesString = modulesString + x + ","
        Next
        If problematicModules.Count() = 0 Then
            MsgBox("Unable to fix this. We can't determine faulting modules.", MsgBoxStyle.Critical)
            Exit Sub
        End If
        modulesString = modulesString.Substring(0, modulesString.Length() - 1)
        Dim prompt = MsgBox("Are you sure to disable these modules: " + vbNewLine +
               modulesString,
               MsgBoxStyle.Exclamation Or MsgBoxStyle.YesNo,
               "Disable mods"
        )
        If prompt = MsgBoxResult.Yes Then
            Dim userModData = loadedModuleJSON("UserData")("SingleplayerData")("ModDatas")("UserModData")
            For Each x In userModData
                Dim moduleId = x("Id").ToString()
                For Each y In problematicModules
                    If moduleId = y AndAlso Not nativeModules.Contains(y) Then
                        x("IsSelected") = "false"
                        Exit For
                    End If
                Next
            Next
            Dim jsonString = JsonConvert.SerializeObject(loadedModuleJSON)
            Debug.Print(jsonString)
            Dim xmlData As XmlDocument = JsonConvert.DeserializeXmlNode(jsonString)
            Dim stringXml = New IO.StringWriter()
            Dim xmlWriter = New XmlTextWriter(stringXml)
            xmlData.WriteTo(xmlWriter)
            Debug.Print(stringXml.ToString())
            File.WriteAllText(xmlPath, stringXml.ToString())
            MsgBox("mods have been disabled")
        End If
    End Sub

    Public Function AnalyseModules()
        'Dim modulePath = Path.GetFullPath(BewDir & "\..\..\Modules\")
        Dim modulePath = Path.GetFullPath(BaseDir & "\..\..\Modules\")

        Dim myDocument = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        Dim loadedModuleJSON = ReadXmlAsJson(myDocument + "\Mount and Blade II Bannerlord\Configs\LauncherData.xml")
        Dim loadedModule = loadedModuleJSON("UserData")("SingleplayerData")("ModDatas")("UserModData")
        Dim loadedModuleList As New List(Of String)
        Dim analysedModuleJSON As New List(Of Object)
        For Each x In loadedModule
            If x("IsSelected") Then
                loadedModuleList.Add(x("Id"))
            End If
        Next

        Dim modulesInGameDirectories = Directory.GetDirectories(modulePath)
        Dim directories = New List(Of String)
        Dim isSteamWorkshopFolderExists = Directory.Exists(Path.GetFullPath(BaseDir & "/../../../../workshop/content/261550"))
        If IsRunningSteam And isSteamWorkshopFolderExists Then
            Dim modulesInSteamWorkshopDirectory = Directory.GetDirectories(Path.GetFullPath(BaseDir & "/../../../../workshop/content/261550"))
            directories.AddRange(modulesInSteamWorkshopDirectory)
        End If
        directories.AddRange(modulesInGameDirectories)
        ' A module is faulting when it is enabled and its id or one of its submodule names appears in either stack.
        Dim stackText = exceptionData.StackTrace & vbLf & If(exceptionData.InnerException?.StackTrace, "")
        Dim inStack = Function(text As String) Not String.IsNullOrEmpty(text) AndAlso stackText.Contains(text)
        '2875090166\\SubModule.xml
        For Each x In directories
            Dim jsondata
            Try
                jsondata = ReadXmlAsJson(x + "\SubModule.xml")
            Catch ex As Exception
                Continue For
            End Try
            jsondata("isModLoaded") = loadedModuleList.Any(Function(f) f.Contains(jsondata("Module")("Id")("@value")))
            jsondata("isPDBIncluded") = False
            jsondata("location") = Path.GetFullPath(x)
            jsondata("manifest") = (Path.GetFullPath(x) + "\SubModule.xml").Replace("\", "\\")
            jsondata("isFaultingMod") = False
            Dim isLoaded As Boolean = CBool(jsondata("isModLoaded"))
            'MAYBE NOT AN ARRAY BUT PLAIN OBJECT INSTEAD
            Dim maybeArray = True
            Try
                Dim subModuleClassType As String = jsondata("Module")("SubModules")("SubModule")("Name")("@value")
                'Dim subModuleClassType As String = jsondata("Module")("SubModules")("SubModule")("SubModuleClassType")("@value")
                'subModuleClassType = subModuleClassType.Substring(0, subModuleClassType.IndexOf("."))
                Dim modId As String = jsondata("Module")("Id")("@value")
                If isLoaded AndAlso (inStack(subModuleClassType) OrElse inStack(modId)) Then jsondata("isFaultingMod") = True
                If (jsondata("isFaultingMod")) Then
                    problematicModules.Add(modId)
                End If
                maybeArray = False
            Catch ex As Exception
            End Try
            Try
                Dim reg = New Regex(".*workshop\\content\\261550\\([0-9]*)")
                Dim matches = reg.Match(Path.GetFullPath(x))
                If matches.Success Then
                    jsondata("WorkshopUrl") = "https://steamcommunity.com/sharedfiles/filedetails/?id=" & matches.Groups()(1).Value
                End If
                For Each dll In jsondata("Module")("SubModules")("SubModule")
                    Dim name As String = dll("Name")("@value")
                    Dim modId As String = jsondata("Module")("Id")("@value")
                    'subModuleClassType = subModuleClassType.Substring(0, subModuleClassType.IndexOf("."))
                    If isLoaded AndAlso (inStack(name) OrElse inStack(modId)) Then jsondata("isFaultingMod") = True ' never cleared by a later submodule
                    Dim result = CheckIsAssemblyLoaded(dll("DLLName")("@value"))
                    If result Then
                        dll("isLoadedInMemory") = True
                    Else
                        dll("isLoadedInMemory") = False
                    End If
                    If (jsondata("isFaultingMod")) Then
                        problematicModules.Add(modId)
                    End If
                Next
            Catch ex As Exception
            End Try

            ' A transpiler's code runs inside the game method, so its mod never shows up in the stack text above.
            Try
                Dim modId As String = jsondata("Module")("Id")("@value")
                If Context IsNot Nothing AndAlso Context.TranspilerModules.Contains(modId) AndAlso isLoaded Then
                    jsondata("isFaultingMod") = True
                    problematicModules.Add(modId)
                End If
            Catch ex As Exception
            End Try

            'widget.Document.InvokeScript("DisplayModulesReport", New String() {JsonConvert.SerializeObject(jsondata)})
            analysedModuleJSON.Add(jsondata)
        Next
        Return JsonConvert.SerializeObject(analysedModuleJSON)
    End Function

    ''' <summary>
    ''' "Check XML files": parses every XML file of the modules on worker threads, in parallel. Workers never touch the
    ''' page (it lives on this window's thread); <see cref="xmlScanTimer"/> passes their results to it, and the end
    ''' result (finished or stopped) is written into <see cref="html"/> so a saved report has it.
    ''' </summary>
    Public Sub ScanAndLintXmls()
        If IsXmlScanRunning() Then Exit Sub
        Dim modulePath = Path.GetFullPath(BaseDir & "\..\..\Modules\")
        Dim workshopPath = If(IsRunningSteam, Path.GetFullPath(modulePath & "../../../workshop/content/261550"), "")
        xmlScanErrors = New ConcurrentQueue(Of String())
        xmlScanFound.Clear()
        xmlScanDone = 0
        xmlScanTotal = 0
        xmlScanCurrent = ""
        xmlScanCancel = New Threading.CancellationTokenSource()
        Dim token = xmlScanCancel.Token
        xmlScan = Task.Run(Sub() LintXmls(modulePath, workshopPath, token))
        xmlScanTimer.Start()
    End Sub
    Public Function IsXmlScanRunning() As Boolean
        Return xmlScan IsNot Nothing AndAlso xmlScanTimer.Enabled
    End Function
    ''' <summary>
    ''' Stops a running XML check (the player is leaving or saving the report) and writes what it found so far into
    ''' the page and the report.
    ''' </summary>
    Public Sub AbortXmlScan()
        If Not IsXmlScanRunning() Then Exit Sub
        xmlScanCancel.Cancel()
        Try
            xmlScan.Wait(5000) ' each worker stops after its current file
        Catch
        End Try
        FinishXmlScan()
    End Sub
    Private Sub LintXmls(modulePath As String, workshopPath As String, token As Threading.CancellationToken)
        Dim files As New List(Of String)
        For Each folder In {modulePath, workshopPath}
            If folder = "" OrElse Not Directory.Exists(folder) Then Continue For
            Try
                files.AddRange(Directory.GetFiles(folder, "*.xml", SearchOption.AllDirectories))
            Catch ex As Exception
                ExceptionContext.WriteLog("BetterExceptionWindow: could not list the xml files in " & folder & ": " & ex.Message)
            End Try
        Next
        xmlScanTotal = files.Count
        Dim options As New ParallelOptions With {.CancellationToken = token}
        Try
            Parallel.ForEach(files, options, Sub(file)
                                                 xmlScanCurrent = file
                                                 Try
                                                     LintXml(file)
                                                 Catch ex As XmlException
                                                     xmlScanErrors.Enqueue({Path.GetFileName(file), file, ex.Message})
                                                 Catch ex As Exception
                                                     ' unreadable (locked, no access): not a typo, leave it out
                                                 End Try
                                                 Threading.Interlocked.Increment(xmlScanDone)
                                             End Sub)
        Catch ex As OperationCanceledException
        End Try
    End Sub
    ''' <summary>
    ''' Reads the whole file and throws XmlException at the first error. Files in <see cref="EngineXmlFolders"/> are
    ''' read by the native engine, which accepts several top-level elements (Atmospheres\Interpolated\*.xml: &lt;atmo&gt;
    ''' then &lt;sun_color&gt;, ...), so they are checked as a fragment; everything else must have a single root.
    ''' Read through a StreamReader like the game does: some language files say encoding="utf-16" but are UTF-8.
    ''' </summary>
    Private Shared Sub LintXml(file As String)
        Dim settings As New XmlReaderSettings With {.DtdProcessing = DtdProcessing.Ignore, .XmlResolver = Nothing}
        If EngineXmlFolders.Any(Function(f) file.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0) Then settings.ConformanceLevel = ConformanceLevel.Fragment
        Using text As New StreamReader(file), reader = XmlReader.Create(text, settings)
            While reader.Read()
            End While
        End Using
    End Sub
    Private Shared ReadOnly EngineXmlFolders As String() = {"\Atmospheres\", "\AssetPackages\"}
    Private Sub xmlScanTimer_Tick(sender As Object, e As EventArgs) Handles xmlScanTimer.Tick
        Try
            ShowXmlScanErrors()
            widget.Document.InvokeScript("xmlScanProgress", New Object() {xmlScanDone, xmlScanTotal, ShortXmlPath(xmlScanCurrent)})
            If xmlScan.IsCompleted Then FinishXmlScan()
        Catch ex As Exception
            xmlScanTimer.Stop()
            ExceptionContext.WriteLog("BetterExceptionWindow: could not show the xml check: " & ex.Message)
        End Try
    End Sub
    Private Sub ShowXmlScanErrors()
        Dim item As String() = Nothing
        While xmlScanErrors.TryDequeue(item)
            xmlScanFound.Add(item)
            Try
                widget.Document.InvokeScript("addXMLDiagResult", item)
            Catch
            End Try
        End While
    End Sub
    ''' <summary>End of the XML check, finished or stopped: last errors on the page, the result into the report.</summary>
    Private Sub FinishXmlScan()
        xmlScanTimer.Stop()
        If xmlScan.IsFaulted Then ExceptionContext.WriteLog("BetterExceptionWindow: xml check failed: " & xmlScan.Exception.GetBaseException().Message)
        ShowXmlScanErrors()
        Dim stopped = xmlScanCancel.IsCancellationRequested
        Dim summary = If(stopped,
            New TextObject("{=BewXmlScanStopped}XML check stopped after {DONE} of {TOTAL} files, {ERRORS} with errors.").
                SetTextVariable("DONE", xmlScanDone).SetTextVariable("TOTAL", xmlScanTotal).SetTextVariable("ERRORS", xmlScanFound.Count).ToString(),
            New TextObject("{=BewXmlScanDone}XML check done: {TOTAL} files, {ERRORS} with errors.").
                SetTextVariable("TOTAL", xmlScanTotal).SetTextVariable("ERRORS", xmlScanFound.Count).ToString())
        ExceptionContext.WriteLog("BetterExceptionWindow: " & summary)
        Dim warn = xmlScanFound.Count > 0 OrElse stopped
        Try
            widget.Document.InvokeScript("finishSearch", New Object() {warn, summary})
        Catch
        End Try
        Dim enc = Function(s As String) WebUtility.HtmlEncode(s)
        Dim result As New StringBuilder(XmlResultStart)
        result.Append("<p><b>").Append(enc(summary)).Append("</b></p>")
        For Each found In xmlScanFound
            result.Append("<div><b>").Append(enc(found(0))).Append("</b><br />").Append(enc(found(1))).
                Append("<div>").Append(enc(found(2))).Append("</div><hr /></div>")
        Next
        result.Append(XmlResultEnd)
        Dim start = html.IndexOf(XmlResultStart, StringComparison.Ordinal)
        Dim finish = html.IndexOf(XmlResultEnd, StringComparison.Ordinal)
        If start >= 0 AndAlso finish > start Then
            html = html.Substring(0, start) & result.ToString() & html.Substring(finish + XmlResultEnd.Length)
        End If
        html = Regex.Replace(html, "<div class='border-blue' id='xml-report'[^>]*>",
            "<div class='border-blue' id='xml-report' style='" & BoxColorStyle(If(warn, "lightgoldenrodyellow", "darkseagreen")) & "'>")
    End Sub
    ''' <summary>
    ''' The XML check for the AI report, in English: "" when the player did not run it; while it still runs, what it
    ''' found so far.
    ''' </summary>
    Private Function XmlCheckForAi() As String
        If xmlScan Is Nothing Then Return ""
        If IsXmlScanRunning() Then ShowXmlScanErrors()
        Dim text As New StringBuilder()
        If IsXmlScanRunning() Then
            text.Append("Still running: ").Append(xmlScanDone).Append(" of ").Append(xmlScanTotal).Append(" files checked so far")
        ElseIf xmlScanCancel.IsCancellationRequested Then
            text.Append("Stopped by the player after ").Append(xmlScanDone).Append(" of ").Append(xmlScanTotal).Append(" files")
        Else
            text.Append("Done: ").Append(xmlScanTotal).Append(" files")
        End If
        text.Append(", ").Append(xmlScanFound.Count).Append(" with XML errors (malformed XML only, not wrong ids or values).").Append(vbLf)
        For Each found In xmlScanFound
            text.Append("- ").Append(found(1)).Append(": ").Append(found(2)).Append(vbLf)
        Next
        Return text.ToString()
    End Function
    ''' <summary>Where the XML check result goes in errorui.htm (only in the saved report: the page shows its own table).</summary>
    Private Const XmlResultStart = "<!--xml-report-result-->"
    Private Const XmlResultEnd = "<!--/xml-report-result-->"
    ''' <summary>"Native\ModuleData\spitems.xml": the path from the module folder (Modules\ or the workshop folder).</summary>
    Private Shared Function ShortXmlPath(file As String) As String
        If String.IsNullOrEmpty(file) Then Return ""
        For Each marker In {"\Modules\", "\261550\"}
            Dim i = file.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase)
            If i >= 0 Then Return file.Substring(i + marker.Length)
        Next
        Return Path.GetFileName(file)
    End Function
    Private xmlScan As Task
    Private xmlScanCancel As New Threading.CancellationTokenSource()
    Private xmlScanErrors As New ConcurrentQueue(Of String())
    ''' <summary>Errors already passed to the page (window thread only): file name, path, message.</summary>
    Private ReadOnly xmlScanFound As New List(Of String())
    Private xmlScanDone As Integer
    Private xmlScanTotal As Integer
    ''' <summary>The file a worker is parsing right now, shown next to the flashlight.</summary>
    Private xmlScanCurrent As String = ""
    Private WithEvents xmlScanTimer As New Windows.Forms.Timer With {.Interval = 150}
    Public Function IsCampaignRunning()
        Return Campaign.Current IsNot Nothing
    End Function
    Public Function GetEmergencySaveName() As String
        RunIntegrityCheck() ' the name and the forensic label depend on the verdict
        Return EmergencySave.GetDefaultName(forensic:=IsForensicSave())
    End Function
    ''' <summary>The advisor said "Do not save": the save is labelled as a forensic copy, not a save to play on.</summary>
    Public Shared Function IsForensicSave() As Boolean
        Return If(Context?.SaveAdvice?.Verdict, SaveVerdict.Safe) = SaveVerdict.DoNotSave
    End Function
    Public Function ForceSave(filename As String)
        Return EmergencySave.Save(filename)
    End Function

    Private Sub widget_Navigating(sender As Object, e As WebBrowserNavigatingEventArgs) Handles widget.Navigating
        If e.Url.ToString() = "about:dummy" Then
            e.Cancel = True
            Exit Sub
        End If
        ' The page is loaded from DocumentText, so its address is about:blank. An in-page link such as
        ' <a href='#integrity-check' onclick=...> becomes a navigation to about:blank#integrity-check, which replaces
        ' the whole report with an empty page. The onclick has already done the scrolling, so just cancel it.
        If e.Url.ToString().StartsWith("about:blank#", StringComparison.OrdinalIgnoreCase) Then
            e.Cancel = True
            Exit Sub
        End If
        Dim isUri = Uri.IsWellFormedUriString(e.Url.ToString(), UriKind.RelativeOrAbsolute)
        If (isUri AndAlso (e.Url.ToString().StartsWith("http://") Or e.Url.ToString().StartsWith("https://"))) Then
            e.Cancel = True
            Try
                Process.Start(e.Url.ToString())
            Catch ex As Exception
            End Try
            Exit Sub
            Try
                Process.Start("firefox.exe", e.Url.ToString())
            Catch ex As Exception
            End Try
            Exit Sub
            Try
                Process.Start("chrome.exe", e.Url.ToString())
            Catch ex As Exception
            End Try
        End If
    End Sub
    Dim dnspyInstall As New DnspyInstaller
    Public Sub InstallDnspy()
        dnspyInstall.Download(
            Sub() widget.Invoke(
                Sub()
                    widget.Document.InvokeScript("Callback_InstallDnspyComplete",
                                                 New String() {1, Nothing})
                End Sub),
            Sub(prog As DnspyInstaller.Progress) widget.Invoke(
            Sub()
                widget.Document.InvokeScript("Callback_InstallDnspyProgress",
                                             New String() {
                                             prog.PercentageDownload,
                                             prog.TotalDownloadedInByte,
                                             prog.SizeInByte})
            End Sub),
            Sub(ex As Exception) widget.Invoke(
                Sub()
                    widget.Document.InvokeScript("Callback_InstallDnspyComplete",
                                                 New String() {0, ex.Message})
                End Sub))
    End Sub
    Public Sub StartDnspyDebugger()
        RestartAndAttachDnspy()
    End Sub
    Public Function IsUnderdebugger()
        Return Debugger.IsAttached
    End Function
    Public Function IsdnSpyAvailable()
        ' Not usable while an install/update (possibly started from the MCM menu) is replacing its files.
        Return Util.IsDnspyAvailable() AndAlso Not DnspyInstaller.IsInstalling
    End Function
    ''' <summary>"old -> new" when a dnSpy update should be offered, "" otherwise. Never blocks (uses the cached release).</summary>
    Public Function GetDnspyUpdateInfo() As String
        Return If(DnspyInstaller.GetUpdateDescription(), "")
    End Function

    Private Sub widget_DocumentCompleted(sender As Object, e As WebBrowserDocumentCompletedEventArgs) Handles widget.DocumentCompleted
        ' Let the page paint the busy box first, then run the checks.
        If Not integrityDone AndAlso Not integrityTimer.Enabled Then integrityTimer.Start()
    End Sub

    Private Sub integrityTimer_Tick(sender As Object, e As EventArgs) Handles integrityTimer.Tick
        integrityTimer.Stop()
        RunIntegrityCheck()
    End Sub

    Private Sub CopyToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles CopyToolStripMenuItem.Click
        widget.Document.ExecCommand("Copy", False, Nothing)
    End Sub

    Private Sub SelectAllToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles SelectAllToolStripMenuItem.Click
        widget.Document.ExecCommand("SelectAll", False, Nothing)
    End Sub

    Private Sub SaveToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles SaveToolStripMenuItem.Click
        widget.Document.InvokeScript("window.print", Nothing)
    End Sub
End Class
