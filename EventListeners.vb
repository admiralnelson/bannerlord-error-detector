Imports System.Reflection
Imports HarmonyLib
Imports TaleWorlds.CampaignSystem

''' <summary>
''' For an exception thrown by a campaign event listener: which listener threw, and which listeners never ran.
''' MbEvent.InvokeList walks a linked list of listeners (new ones are added at the head) and stops at the first that
''' throws, so every listener after it in the list was skipped for this event. They are often vanilla behaviours, and
''' tell which parts of the game logic did not happen.
''' Read through reflection while the error window is open (the world is frozen, main thread only).
''' </summary>
Public Module EventListeners
    Public Class Result
        ''' <summary>The CampaignEvents member that dispatched, e.g. "OnHeroKilled".</summary>
        Public EventName As String = ""
        ''' <summary>"Type.Method (module)" of the listener that threw.</summary>
        Public Thrower As String = ""
        ''' <summary>"Type.Method (module)" of the listeners that did not run, in list order.</summary>
        Public Skipped As New List(Of String)
        ''' <summary>Listeners in the whole list (ran + threw + skipped).</summary>
        Public Total As Integer
    End Class

    Private Const OpLdfld As Byte = &H7B

    ''' <summary>Returns Nothing when the frames do not show a campaign event listener throwing.</summary>
    Public Function Analyze(frames As List(Of StackFrame), moduleOf As Func(Of Assembly, String)) As Result
        ' Frames are innermost-first, each exception's frames from the throw point outwards:
        ' ... listener method, MbEvent.InvokeList, [MbEvent.Invoke], CampaignEvents.<Event>, ...
        Dim invokeIndex = frames.FindIndex(Function(f) IsInvokeList(ExceptionContext.FrameMethod(f)))
        If invokeIndex <= 0 Then Return Nothing
        Dim listenerMethod = ExceptionContext.FrameMethod(frames(invokeIndex - 1))
        Dim eventMethod As MethodBase = Nothing
        For i = invokeIndex + 1 To frames.Count - 1
            Dim m = ExceptionContext.FrameMethod(frames(i))
            If m?.DeclaringType Is GetType(CampaignEvents) Then
                eventMethod = m
                Exit For
            End If
        Next
        Dim events = TryCast(AccessTools.Property(GetType(CampaignEvents), "Instance")?.GetValue(Nothing), CampaignEvents) ' private static
        If eventMethod Is Nothing OrElse events Is Nothing Then Return Nothing

        Dim eventObject = FindEventObject(eventMethod, events)
        If eventObject Is Nothing Then Return Nothing
        Dim head = FindField(eventObject.GetType(), "_nonSerializedListenerList")?.GetValue(eventObject)

        Dim result As New Result With {.EventName = eventMethod.Name}
        Dim foundThrower = False
        Dim record = head
        Dim guard = 0
        While record IsNot Nothing AndAlso guard < 10000
            guard += 1
            result.Total += 1
            Dim action = TryCast(record.GetType().GetProperty("Action", BindingFlags.Instance Or BindingFlags.Public Or BindingFlags.NonPublic)?.GetValue(record), [Delegate])
            Dim owner = record.GetType().GetProperty("Owner", BindingFlags.Instance Or BindingFlags.Public Or BindingFlags.NonPublic)?.GetValue(record)
            Dim text = Describe(action, owner, moduleOf)
            If foundThrower Then
                result.Skipped.Add(text)
            ElseIf action IsNot Nothing AndAlso SameMethod(action.Method, listenerMethod) Then
                foundThrower = True
                result.Thrower = text
            End If
            record = FindField(record.GetType(), "Next")?.GetValue(record)
        End While
        Return If(foundThrower, result, Nothing)
    End Function

    Private Function IsInvokeList(method As MethodBase) As Boolean
        Dim type = method?.DeclaringType
        Return type IsNot Nothing AndAlso method.Name = "InvokeList" AndAlso
               (type.Name.StartsWith("MbEvent") OrElse type.Name.StartsWith("ReferenceMBEvent")) AndAlso
               type.Namespace = "TaleWorlds.CampaignSystem"
    End Function

    ''' <summary>
    ''' The MbEvent object a CampaignEvents method invokes, found from the field its IL loads (ldfld of an MbEvent
    ''' field), so it does not depend on field naming.
    ''' </summary>
    Private Function FindEventObject(eventMethod As MethodBase, events As CampaignEvents) As Object
        Dim il = eventMethod.GetMethodBody()?.GetILAsByteArray()
        If il Is Nothing Then Return Nothing
        For i = 0 To il.Length - 5
            If il(i) <> OpLdfld Then Continue For
            Dim token = BitConverter.ToInt32(il, i + 1)
            Dim field As FieldInfo = Nothing
            Try
                field = eventMethod.Module.ResolveField(token)
            Catch
                Continue For
            End Try
            If field Is Nothing OrElse field.DeclaringType IsNot GetType(CampaignEvents) Then Continue For
            Dim value = field.GetValue(events)
            If value IsNot Nothing AndAlso FindField(value.GetType(), "_nonSerializedListenerList") IsNot Nothing Then Return value
        Next
        Return Nothing
    End Function

    Private Function FindField(type As Type, name As String) As FieldInfo
        While type IsNot Nothing
            Dim field = type.GetField(name, BindingFlags.Instance Or BindingFlags.Public Or BindingFlags.NonPublic Or BindingFlags.DeclaredOnly)
            If field IsNot Nothing Then Return field
            type = type.BaseType
        End While
        Return Nothing
    End Function

    Private Function SameMethod(a As MethodBase, b As MethodBase) As Boolean
        If a Is Nothing OrElse b Is Nothing Then Return False
        Return a Is b OrElse (a.MetadataToken = b.MetadataToken AndAlso a.Module Is b.Module)
    End Function

    Private Function Describe(action As [Delegate], owner As Object, moduleOf As Func(Of Assembly, String)) As String
        Dim method = action?.Method
        Dim type = If(owner?.GetType(), method?.DeclaringType)
        Dim name = If(type?.Name, "?") & "." & If(method?.Name, "?")
        Dim asm = If(method?.DeclaringType?.Assembly, type?.Assembly)
        Dim moduleId = If(asm Is Nothing, "", moduleOf(asm))
        Return name & If(moduleId = "", " (" & If(asm?.GetName().Name, "?") & ")", " (" & moduleId & ")")
    End Function
End Module
