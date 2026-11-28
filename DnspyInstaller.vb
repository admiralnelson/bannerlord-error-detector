Imports System.ComponentModel
Imports System.IO
Imports System.Net
Imports System.Threading
Imports System.IO.Compression
Imports Newtonsoft.Json.Linq

''' <summary>
''' Installs and updates dnSpy from dnSpyEx (https://github.com/dnSpyEx/dnSpy), the maintained fork.
''' The original dnSpy (github.com/dnSpy/dnSpy, last release v6.1.8) is archived.
'''
''' The installed version is recorded in &lt;dnspy dir&gt;\bew-dnspy-version.txt. An install without that file is the
''' old v6.1.8 from the archived project and is always offered an update.
''' </summary>
Public Class DnspyInstaller
    Private Const ReleasesApi As String = "https://api.github.com/repos/dnSpyEx/dnSpy/releases/latest"
    Private Const AssetName As String = "dnSpy-netframework.zip" ' same flavour BEW always used (runs on .NET Framework, 64-bit dnSpy.exe)
    ' Used when the GitHub API is unreachable or rate limited (60 requests/hour without a token).
    Private Const PinnedTag As String = "v6.6.0"
    Private Const PinnedUrl As String = "https://github.com/dnSpyEx/dnSpy/releases/download/v6.6.0/dnSpy-netframework.zip"
    Private Const VersionFileName As String = "bew-dnspy-version.txt"
    Private Const UserAgent As String = "BetterExceptionWindow"

    Public ReadOnly Property PathToDownload As String
        Get
            Return BewTemp & "\dnspy.zip"
        End Get
    End Property

    Public Structure Progress
        Public SizeInByte As Int64
        Public TotalDownloadedInByte As Int64
        Public PercentageDownload As Single
    End Structure

    Public Class ReleaseInfo
        Public Tag As String
        Public Url As String
    End Class

    Dim workerThread As Thread
    Public Function IsBusy()
        Return workerThread IsNot Nothing
    End Function

    Private Shared installsRunning As Integer
    ''' <summary>
    ''' True while any download/install/update is running (from the MCM menu or the error window).
    ''' dnSpy's files are being replaced then, so it must not be started or attached.
    ''' </summary>
    Public Shared ReadOnly Property IsInstalling As Boolean
        Get
            Return Volatile.Read(installsRunning) > 0
        End Get
    End Property

    ' ---------------------------------------------------------------- version info

    Private Shared latestCache As ReleaseInfo
    Private Shared ReadOnly latestLock As New Object()

    ''' <summary>Latest dnSpyEx release (cached for the session). Nothing when GitHub cannot be reached.</summary>
    Public Shared Function GetLatestRelease(Optional timeoutMs As Integer = 8000) As ReleaseInfo
        SyncLock latestLock
            If latestCache IsNot Nothing Then Return latestCache
        End SyncLock
        Try
            EnableModernTls()
            Dim request = CType(WebRequest.Create(ReleasesApi), HttpWebRequest)
            request.UserAgent = UserAgent ' GitHub rejects API calls without one
            request.Accept = "application/vnd.github+json"
            request.Timeout = timeoutMs
            request.ReadWriteTimeout = timeoutMs
            Using response = request.GetResponse(), reader As New StreamReader(response.GetResponseStream())
                Dim json = JObject.Parse(reader.ReadToEnd())
                Dim tag = json("tag_name")?.ToString()
                Dim asset = json("assets")?.FirstOrDefault(Function(a) String.Equals(a("name")?.ToString(), AssetName, StringComparison.OrdinalIgnoreCase))
                Dim url = asset?("browser_download_url")?.ToString()
                If String.IsNullOrEmpty(tag) OrElse String.IsNullOrEmpty(url) Then Return Nothing
                Dim info As New ReleaseInfo With {.Tag = tag, .Url = url}
                SyncLock latestLock
                    latestCache = info
                End SyncLock
                Return info
            End Using
        Catch ex As Exception
            Console.WriteLine("BetterExceptionWindow: could not check the latest dnSpyEx release: " & ex.Message)
            Return Nothing
        End Try
    End Function

    ''' <summary>Cached latest release without touching the network (Nothing if not fetched yet).</summary>
    Public Shared ReadOnly Property CachedLatestRelease As ReleaseInfo
        Get
            SyncLock latestLock
                Return latestCache
            End SyncLock
        End Get
    End Property

    Public Shared Function IsInstalled() As Boolean
        Return File.Exists(Path.Combine(DnspyDir, "dnSpy.exe")) AndAlso Directory.Exists(Path.Combine(DnspyDir, "bin"))
    End Function

    ''' <summary>True for the archived original dnSpy (installed by older BEW versions, no version file).</summary>
    Public Shared Function IsLegacyInstall() As Boolean
        Return IsInstalled() AndAlso Not File.Exists(Path.Combine(DnspyDir, VersionFileName))
    End Function

    ''' <summary>"v6.6.0", "v6.1.8 (original dnSpy)" for old installs, or Nothing when not installed.</summary>
    Public Shared Function GetInstalledVersion() As String
        If Not IsInstalled() Then Return Nothing
        Dim versionFile = Path.Combine(DnspyDir, VersionFileName)
        If File.Exists(versionFile) Then Return File.ReadAllText(versionFile).Trim()
        Try
            Dim v = FileVersionInfo.GetVersionInfo(Path.Combine(DnspyDir, "dnSpy.exe"))
            Return $"v{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart} (original dnSpy)"
        Catch
            Return "unknown version (original dnSpy)"
        End Try
    End Function

    ''' <summary>
    ''' Text like "v6.1.8 (original dnSpy) -> v6.6.0" when an update should be offered, otherwise Nothing.
    ''' Uses only the cached release info, so it never blocks.
    ''' </summary>
    Public Shared Function GetUpdateDescription() As String
        If Not IsInstalled() Then Return Nothing
        Dim installed = GetInstalledVersion()
        Dim latest = CachedLatestRelease
        If latest Is Nothing Then
            Return If(IsLegacyInstall(), installed & " -> dnSpyEx", Nothing)
        End If
        If IsLegacyInstall() OrElse IsNewer(latest.Tag, installed) Then Return installed & " -> " & latest.Tag
        Return Nothing
    End Function

    Private Shared Function IsNewer(candidateTag As String, installedTag As String) As Boolean
        Dim a = ParseTag(candidateTag), b = ParseTag(installedTag)
        If a Is Nothing OrElse b Is Nothing Then Return Not String.Equals(candidateTag, installedTag, StringComparison.OrdinalIgnoreCase)
        Return a > b
    End Function

    Private Shared Function ParseTag(tag As String) As System.Version
        If String.IsNullOrEmpty(tag) Then Return Nothing
        Dim m = Text.RegularExpressions.Regex.Match(tag, "\d+(\.\d+){1,3}")
        Dim v As System.Version = Nothing
        Return If(m.Success AndAlso System.Version.TryParse(m.Value, v), v, Nothing)
    End Function

    ' ---------------------------------------------------------------- install / update

    ''' <summary>Downloads the latest dnSpyEx and installs it, replacing any existing dnSpy (also used for updates).</summary>
    Public Sub Download(callbackComplete As Action,
                        callbackProgress As Action(Of Progress),
                        Optional callbackError As Action(Of Exception) = Nothing)
        If workerThread IsNot Nothing Then Exit Sub
        If callbackError Is Nothing Then callbackError =
            Sub(a As Exception)
            End Sub
        ' Only one install at a time across BEW (MCM menu + error window share the same zip and folder).
        If Interlocked.CompareExchange(installsRunning, 1, 0) <> 0 Then
            callbackError(New InvalidOperationException("dnSpy is already being installed, please wait."))
            Exit Sub
        End If
        ' Wrap the callbacks so the "installing" flag is cleared exactly once, before the caller is notified.
        Dim userComplete = callbackComplete, userError = callbackError
        callbackComplete = Sub()
                               Volatile.Write(installsRunning, 0)
                               userComplete()
                           End Sub
        callbackError = Sub(ex As Exception)
                            Volatile.Write(installsRunning, 0)
                            userError(ex)
                        End Sub

        workerThread = New Thread(
            Sub()
                Try
                    EnsureDnspyNotRunning(DnspyDir)
                    Dim release = If(GetLatestRelease(), New ReleaseInfo With {.Tag = PinnedTag, .Url = PinnedUrl})
                    Dim downloader As New WebClient()
                    downloader.Headers.Add(HttpRequestHeader.UserAgent, UserAgent)
                    AddHandler downloader.DownloadProgressChanged,
                        Sub(o As Object, progressArg As DownloadProgressChangedEventArgs)
                            callbackProgress(New Progress With {
                                .TotalDownloadedInByte = progressArg.BytesReceived,
                                .SizeInByte = progressArg.TotalBytesToReceive,
                                .PercentageDownload = progressArg.ProgressPercentage})
                        End Sub
                    AddHandler downloader.DownloadFileCompleted,
                        Sub(o As Object, evt As AsyncCompletedEventArgs)
                            Try
                                If evt.Error IsNot Nothing Then Throw evt.Error
                                InstallFromZip(PathToDownload, release.Tag)
                            Catch ex As Exception
                                workerThread = Nothing
                                callbackError(ex)
                                Exit Sub
                            End Try
                            workerThread = Nothing
                            callbackComplete()
                        End Sub
                    EnableModernTls()
                    downloader.DownloadFileAsync(New Uri(release.Url), PathToDownload)
                Catch ex As Exception
                    workerThread = Nothing
                    callbackError(ex)
                End Try
            End Sub)
        Try
            If Not Directory.Exists(BewTemp) Then Directory.CreateDirectory(BewTemp)
            workerThread.Start()
        Catch ex As Exception
            ' Anything failing before the worker runs must still release the "installing" flag.
            workerThread = Nothing
            callbackError(ex)
        End Try
    End Sub

    ''' <summary>
    ''' Extracts into a staging folder first, so a broken download never destroys a working install,
    ''' then swaps the staged files into place.
    ''' </summary>
    Private Shared Sub InstallFromZip(zipPath As String, tag As String)
        InstallFromZipTo(zipPath, tag, DnspyDir)
    End Sub

    ''' <summary>Install into <paramref name="targetDir"/>; a parameter only so it can be tested outside the game.</summary>
    Friend Shared Sub InstallFromZipTo(zipPath As String, tag As String, targetDir As String)
        Dim target = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar)
        Dim staging = target & ".new"
        If Directory.Exists(staging) Then Directory.Delete(staging, True)
        ExtractZip(zipPath, staging)
        If Not File.Exists(Path.Combine(staging, "dnSpy.exe")) Then
            Directory.Delete(staging, True)
            Throw New InvalidDataException("The downloaded archive does not contain dnSpy.exe")
        End If

        EnsureDnspyNotRunning(target)
        Directory.CreateDirectory(target)
        For Each old In Directory.EnumerateFileSystemEntries(target)
            If String.Equals(Path.GetFileName(old), "keep me.txt", StringComparison.OrdinalIgnoreCase) Then Continue For
            If Directory.Exists(old) Then Directory.Delete(old, True) Else File.Delete(old)
        Next
        For Each entry In Directory.EnumerateFileSystemEntries(staging)
            Dim dest = Path.Combine(target, Path.GetFileName(entry))
            If Directory.Exists(entry) Then Directory.Move(entry, dest) Else File.Move(entry, dest)
        Next
        Directory.Delete(staging, True)
        File.WriteAllText(Path.Combine(target, VersionFileName), tag)
        Try
            File.Delete(zipPath)
        Catch
        End Try
    End Sub

    ''' <summary>dnSpy's files are locked while it runs from the BEW folder.</summary>
    Private Shared Sub EnsureDnspyNotRunning(installDir As String)
        Dim dir = Path.GetFullPath(installDir)
        For Each name In {"dnSpy", "dnSpy-x86"}
            For Each p In Process.GetProcessesByName(name)
                Try
                    If p.MainModule.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase) Then
                        Throw New IOException("dnSpy is running. Close dnSpy first, then try again.")
                    End If
                Catch ex As IOException
                    Throw
                Catch
                    ' cannot inspect that process (other bitness / access denied): not ours to worry about
                End Try
            Next
        Next
    End Sub

    Private Shared Sub EnableModernTls()
        ServicePointManager.Expect100Continue = True
        ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol Or SecurityProtocolType.Tls12
    End Sub

    ''' <summary>
    ''' Extracts every entry of <paramref name="zipPath"/> into <paramref name="destDir"/>, overwriting existing files.
    ''' Rejects entries whose path would land outside <paramref name="destDir"/> (zip-slip / directory traversal).
    ''' </summary>
    Private Shared Sub ExtractZip(zipPath As String, destDir As String)
        Dim root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) & Path.DirectorySeparatorChar
        Directory.CreateDirectory(root)
        Using archive = ZipFile.OpenRead(zipPath)
            For Each entry In archive.Entries
                Dim target = Path.GetFullPath(Path.Combine(root, entry.FullName))
                If Not target.StartsWith(root, StringComparison.OrdinalIgnoreCase) Then
                    Throw New IOException("Zip entry points outside the target directory: " & entry.FullName)
                End If
                If String.IsNullOrEmpty(entry.Name) Then
                    Directory.CreateDirectory(target) ' directory entry
                Else
                    Directory.CreateDirectory(Path.GetDirectoryName(target))
                    entry.ExtractToFile(target, True)
                End If
            Next
        End Using
    End Sub
End Class
