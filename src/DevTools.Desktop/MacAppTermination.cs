using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DevTools.Desktop;

/// <summary>
/// Runs a callback when macOS quits the app: ⌘Q, the app menu's Quit item, the Dock's Quit, or logging out.
/// </summary>
/// <remarks>
/// All of those call <c>-[NSApplication terminate:]</c>, which calls the C <c>exit()</c> from inside the Cocoa run
/// loop. <c>PhotinoWindow.WaitForClose()</c> never returns, so the shutdown code after it in <c>Main</c> never runs,
/// and .NET's <c>AppDomain.ProcessExit</c> does not fire before C++ static destructors either. Just before that
/// <c>exit()</c>, AppKit posts <c>NSApplicationWillTerminateNotification</c> on the main thread; this class observes
/// it. Photino's own app delegate does not implement <c>applicationWillTerminate:</c>, so there is nothing to chain.
/// </remarks>
// DEV NOTE: calling Objective-C from C# without a binding library. The Objective-C runtime is a plain C API
// (objc_getClass, sel_registerName, objc_msgSend), so P/Invoke can drive it, the way cgo calls C from Go.
// [LibraryImport] is the source-generated P/Invoke: the marshalling code is written at compile time instead of at
// run time, which is why the project needs AllowUnsafeBlocks.
[SupportedOSPlatform("macos")]
internal static partial class MacAppTermination
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string ObserverClassName = "DevToolsTerminationObserver";

    private static Action? _onTerminate;

    /// <summary>Calls <paramref name="onTerminate"/> on the main thread when the app is about to quit. Call it once.</summary>
    public static void Register(Action onTerminate)
    {
        if (_onTerminate is not null)
        {
            throw new InvalidOperationException("The termination callback is already registered.");
        }

        _onTerminate = onTerminate;

        // NSNotificationCenter lives in Foundation, which nothing may have loaded yet (Photino loads AppKit later).
        NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation");

        // An NSObject subclass with one method, willTerminate:, implemented by WillTerminate below.
        var observerClass = objc_allocateClassPair(objc_getClass("NSObject"), ObserverClassName, 0);
        var willTerminate = sel_registerName("willTerminate:");
        unsafe
        {
            // "v@:@" is the method's type encoding: returns void, takes self (@), _cmd (:) and the notification (@).
            class_addMethod(observerClass, willTerminate, (nint)(delegate* unmanaged<nint, nint, nint, void>)&WillTerminate, "v@:@");
        }

        objc_registerClassPair(observerClass);

        // The observer is never released: it must live until the process ends.
        var observer = Send(Send(observerClass, sel_registerName("alloc")), sel_registerName("init"));
        var center = Send(objc_getClass("NSNotificationCenter"), sel_registerName("defaultCenter"));
        // The constant NSApplicationWillTerminateNotification is an NSString with its own name as its value.
        var name = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), "NSApplicationWillTerminateNotification");
        Send(center, sel_registerName("addObserver:selector:name:object:"), observer, willTerminate, name, 0);
    }

    // DEV NOTE: [UnmanagedCallersOnly] makes a static method callable from native code through a raw function
    // pointer (&WillTerminate above), like a cgo //export function. An exception must never escape it: there is no
    // .NET caller to catch it, so the runtime would crash the process.
    [UnmanagedCallersOnly]
    private static void WillTerminate(nint self, nint selector, nint notification)
    {
        try
        {
            _onTerminate?.Invoke();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Shutting down on quit failed: {ex}");
        }
    }

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_allocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(ObjC)]
    private static partial void objc_registerClassPair(nint cls);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool class_addMethod(nint cls, nint selector, nint implementation, string types);

    // DEV NOTE: objc_msgSend is one C function with no fixed signature; each call site declares the exact one it
    // needs (on Apple silicon a mismatched signature passes arguments in the wrong registers).
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void Send(nint receiver, nint selector, nint observer, nint observerSelector, nint name, nint sender);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SendString(nint receiver, nint selector, string value);
}
