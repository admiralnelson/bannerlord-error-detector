Imports System.ComponentModel
Imports System.IO
Imports System.Net
Imports System.Threading
Imports System.IO.Compression

Public Class DnspyInstaller
    Public ReadOnly Url As String =
        "https://github.com/dnSpy/dnSpy/releases/download/v6.1.8/dnSpy-netframework.zip"
    Public ReadOnly PathToDownload As String =
        BewTemp & "\dnspy.zip"
    Public Structure Progress
        Public SizeInByte As Int64
        Public TotalDownloadedInByte As Int64
        Public PercentageDownload As Single
    End Structure
    Dim workerThread As Thread
    Public Function IsBusy()
        Return workerThread IsNot Nothing
    End Function
    Public Sub Download(callbackComplete As Action,
                        callbackProgress As Action(Of Progress),
                        Optional callbackError As Action(Of Exception) = Nothing)
        If workerThread IsNot Nothing Then Exit Sub
        If Not Directory.Exists(BewTemp) Then Directory.CreateDirectory(BewTemp)
        If callbackError Is Nothing Then callbackError =
            Sub(a As Exception)
            End Sub

        ServicePointManager.Expect100Continue = True
        ServicePointManager.SecurityProtocol =
            SecurityProtocolType.Tls Or
            SecurityProtocolType.Tls11 Or
            SecurityProtocolType.Tls12 Or
            SecurityProtocolType.Ssl3

        workerThread = New Thread(
            Sub()
                Dim downloader As New WebClient()
                AddHandler downloader.DownloadProgressChanged,
                Sub(o As Object, progressArg As DownloadProgressChangedEventArgs)
                    Dim p As New Progress
                    With p
                        .TotalDownloadedInByte = progressArg.BytesReceived
                        .SizeInByte = progressArg.TotalBytesToReceive
                        .PercentageDownload = progressArg.ProgressPercentage
                    End With
                    callbackProgress(p)
                End Sub
                AddHandler downloader.DownloadFileCompleted,
                Sub(o As Object, evt As AsyncCompletedEventArgs)
                    If evt.Error Is Nothing Then
                        Try
                            ExtractZip(PathToDownload, DnspyDir)
                        Catch ex As Exception
                            workerThread = Nothing
                            callbackError(ex)
                            Exit Sub
                        End Try
                        callbackComplete()
                    Else
                        callbackError(evt.Error)
                    End If
                    workerThread = Nothing
                End Sub
                downloader.DownloadFileAsync(New Uri(Url), PathToDownload)
            End Sub)
        workerThread.Start()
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
