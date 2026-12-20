namespace AI.Browser;

using System.Runtime.InteropServices;
using AI.Contracts;

internal static partial class GtkProbe
{
    private const string Gtk = "libgtk-3.so.0";
    private const string Gdk = "libgdk-3.so.0";

    [LibraryImport(Gtk, EntryPoint = "gtk_widget_get_window")]
    private static partial nint WidgetWindow(nint view);
    [LibraryImport(Gtk, EntryPoint = "gtk_widget_get_allocated_width")]
    private static partial int WidgetWidth(nint view);
    [LibraryImport(Gtk, EntryPoint = "gtk_widget_get_allocated_height")]
    private static partial int WidgetHeight(nint view);
    [LibraryImport(Gtk, EntryPoint = "gtk_widget_event")]
    private static partial int Dispatch(nint view, nint ev);
    [LibraryImport(Gdk, EntryPoint = "gdk_window_get_display")]
    private static partial nint Display(nint window);
    [LibraryImport(Gdk, EntryPoint = "gdk_display_get_default_seat")]
    private static partial nint Seat(nint display);
    [LibraryImport(Gdk, EntryPoint = "gdk_seat_get_pointer")]
    private static partial nint Pointer(nint seat);
    [LibraryImport(Gdk, EntryPoint = "gdk_event_new")]
    private static partial nint NewEvent(int type);
    [LibraryImport(Gdk, EntryPoint = "gdk_event_free")]
    private static partial void FreeEvent(nint ev);
    [LibraryImport(Gdk, EntryPoint = "gdk_event_set_device")]
    private static partial void SetDevice(nint ev, nint device);
    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_ref")]
    private static partial nint Retain(nint obj);

    [LibraryImport(Gdk, EntryPoint = "gdk_seat_get_keyboard")]
    private static partial nint Keyboard(nint seat);
    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_execute_editing_command_with_argument", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void Edit(nint view, string command, string text);
    [LibraryImport(WebKit, EntryPoint = "webkit_web_view_execute_editing_command", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void Action(nint view, string command);
    [LibraryImport(Gtk, EntryPoint = "gtk_widget_size_allocate")]
    private static partial void Allocate(nint view, in Allocation allocation);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Allocation(int X, int Y, int Width, int Height);

    public static unsafe Task InputAsync(nint view, BrowserCommand command)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc((view, command, ready));
        if (Idle(&Input, GCHandle.ToIntPtr(handle)) == 0)
        {
            handle.Free();
            throw new InvalidOperationException("GTK context unavailable.");
        }
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [UnmanagedCallersOnly]
    private static int Input(nint state)
    {
        var handle = GCHandle.FromIntPtr(state);
        var (view, command, ready) = ((nint, BrowserCommand, TaskCompletionSource))handle.Target!;
        try
        {
            var window = WidgetWindow(view);
            if (window == 0 || IntPtr.Size != 8) throw new PlatformNotSupportedException();
            var pointer = Pointer(Seat(Display(window)));
            var width = WidgetWidth(view);
            var height = WidgetHeight(view);
            var x = command.X * width;
            var y = command.Y * height;
            void Send(int type)
            {
                var ev = NewEvent(type);
                try
                {
                    // GTK 3 LP64 GdkEventButton, GdkEventMotion and GdkEventScroll.
                    Marshal.WriteIntPtr(ev, 8, Retain(window));
                    Marshal.WriteByte(ev, 16, 1);
                    Marshal.WriteInt32(ev, 20, Environment.TickCount);
                    Marshal.WriteInt64(ev, 24, BitConverter.DoubleToInt64Bits(x));
                    Marshal.WriteInt64(ev, 32, BitConverter.DoubleToInt64Bits(y));
                    if (type == 31) Marshal.WriteInt32(ev, 44, command.Text == "up" ? 0 : 1);
                    else
                    {
                        if (type != 4) Marshal.WriteInt32(ev, 48, 256);
                        if (type != 3) Marshal.WriteInt32(ev, 52, 1);
                    }
                    SetDevice(ev, pointer);
                    _ = Dispatch(view, ev);
                }
                finally { FreeEvent(ev); }
            }
            if (command.Action == "viewport")
            {
                var size = command.Text switch
                {
                    "phone" => new Allocation(0, 0, 390, 844),
                    "tablet" => new Allocation(0, 0, 768, 1024),
                    _ => new Allocation(0, 0, 1280, 720)
                };
                Allocate(view, in size);
            }
            else if (command.Action == "text") Edit(view, "InsertText", command.Text!);
            else if (command.Action == "key" && command.Text != "Tab")
            {
                Action(view, command.Text switch
                {
                    "Backspace" => "DeleteBackward", "Delete" => "DeleteForward", "Enter" => "InsertNewline",
                    "Home" => "MoveToBeginningOfLine", "End" => "MoveToEndOfLine",
                    "ArrowLeft" => "MoveLeft", "ArrowRight" => "MoveRight", "ArrowDown" => "MoveDown",
                    "ArrowUp" => "MoveUp", _ => throw new ArgumentException("Unsupported key.")
                });
            }
            else if (command.Action == "key")
            {
                const int key = 0xff09; // GDK_KEY_Tab
                foreach (var type in new[] { 8, 9 })
                {
                    var ev = NewEvent(type);
                    try
                    {
                        Marshal.WriteIntPtr(ev, 8, Retain(window));
                        Marshal.WriteByte(ev, 16, 1);
                        Marshal.WriteInt32(ev, 20, Environment.TickCount);
                        Marshal.WriteInt32(ev, 28, key);
                        SetDevice(ev, Keyboard(Seat(Display(window))));
                        _ = Dispatch(view, ev);
                    }
                    finally { FreeEvent(ev); }
                }
            }
            else if (command.Action == "scroll") Send(31);
            else
            {
                Send(4);
                try
                {
                    if (command.Action == "drag")
                        for (var i = 1; i <= 12; i++)
                        {
                            x = width * (command.X + (command.EndX!.Value - command.X) * i / 12);
                            y = height * (command.Y + (command.EndY!.Value - command.Y) * i / 12);
                            Send(3);
                        }
                }
                finally { Send(7); }
            }
            ready.TrySetResult();
        }
        catch (Exception e) { ready.TrySetException(e); }
        finally { handle.Free(); }
        return 0;
    }
}
