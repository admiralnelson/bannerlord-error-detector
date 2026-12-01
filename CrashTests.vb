Imports TaleWorlds.CampaignSystem
Imports TaleWorlds.Library

''' <summary>
''' Crash tests for BEW's own features. Lives in the main BEW assembly (loaded at startup) so the console command is
''' registered: the engine collects console commands from the assemblies already loaded, and the MCM UI assembly is
''' loaded later.
''' </summary>
Public Module CrashTests
    ''' <summary>Owner of the hourly listener; ClearListeners removes it by this key.</summary>
    Private ReadOnly HourlyOwner As New Object()
    ''' <summary>The campaign the listener was added to. A non-serialized listener is gone with its campaign.</summary>
    Private hourlyCampaign As WeakReference = Nothing

    ''' <summary>True when the hourly crash test is active in the current campaign.</summary>
    Public ReadOnly Property IsHourlyCrashOn As Boolean
        Get
            Dim current = Campaign.Current
            Return current IsNot Nothing AndAlso hourlyCampaign IsNot Nothing AndAlso hourlyCampaign.Target Is current
        End Get
    End Property

    ''' <summary>
    ''' Throws from an hourly campaign listener on every campaign hour, like a broken mod listener. Tests repeated
    ''' errors, pausing, ignoring, tainted saves and the emergency save. Returns False outside a campaign.
    ''' </summary>
    Public Function SetHourlyCrash(enabled As Boolean) As Boolean
        If Campaign.Current Is Nothing Then Return False
        If enabled = IsHourlyCrashOn Then Return True
        If enabled Then
            CampaignEvents.HourlyTickEvent.AddNonSerializedListener(HourlyOwner,
                Sub()
                    Throw New InvalidOperationException("BEW crash test: exception in an hourly campaign listener")
                End Sub)
            hourlyCampaign = New WeakReference(Campaign.Current)
        Else
            CampaignEvents.HourlyTickEvent.ClearListeners(HourlyOwner)
            hourlyCampaign = Nothing
        End If
        Return True
    End Function

    ''' <summary>bew.crash_hourly [on|off] — without an argument it toggles.</summary>
    <CommandLineFunctionality.CommandLineArgumentFunction("crash_hourly", "bew")>
    Public Function CrashHourlyCommand(args As List(Of String)) As String
        If Campaign.Current Is Nothing Then Return "Start or load a campaign first."
        Dim wanted As Boolean
        Dim arg = If(args IsNot Nothing AndAlso args.Count > 0, args(0).Trim().ToLowerInvariant(), "")
        Select Case arg
            Case "" : wanted = Not IsHourlyCrashOn
            Case "on", "1", "true" : wanted = True
            Case "off", "0", "false" : wanted = False
            Case Else : Return "Usage: bew.crash_hourly [on|off]   (no argument toggles)"
        End Select
        SetHourlyCrash(wanted)
        Return If(IsHourlyCrashOn,
                  "Hourly crash test is ON: an exception is thrown on every campaign hour. Turn it off with: bew.crash_hourly off",
                  "Hourly crash test is OFF.")
    End Function
End Module
