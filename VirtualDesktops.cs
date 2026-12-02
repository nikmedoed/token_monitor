using System;
using System.Runtime.InteropServices;

namespace TokenMonitor;

static class VirtualDesktops
{
    // Explorer's pinning service is separate from the public IVirtualDesktopManager.
    private static readonly Guid ShellClass = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid PinService = new("B5A399E7-1C87-46B8-88E9-FC5747B171BD");

    public static bool TryPinWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return false;
        object? shellObject = null, collectionObject = null, pinsObject = null;
        IView? view = null;
        try
        {
            shellObject = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellClass, throwOnError: true)!);
            var shell = (IShellServices)shellObject!;
            Guid collectionId = typeof(IViews).GUID;
            collectionObject = shell.QueryService(in collectionId, in collectionId);
            var collection = (IViews)collectionObject;
            Marshal.ThrowExceptionForHR(collection.GetViewForHwnd(handle, out view));
            if (view is null) return false;

            Guid pinId = typeof(IPinnedApps).GUID;
            pinsObject = shell.QueryService(in PinService, in pinId);
            var pins = (IPinnedApps)pinsObject;
            if (!pins.IsViewPinned(view)) pins.PinView(view);
            return pins.IsViewPinned(view);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            if (pinsObject is not null) Marshal.ReleaseComObject(pinsObject);
            if (view is not null) Marshal.ReleaseComObject(view);
            if (collectionObject is not null) Marshal.ReleaseComObject(collectionObject);
            if (shellObject is not null) Marshal.ReleaseComObject(shellObject);
        }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServices
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(in Guid service, in Guid iid);
    }

    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IViews
    {
        void GetViews();
        void GetViewsByZOrder();
        void GetViewsByAppUserModelId();
        [PreserveSig]
        int GetViewForHwnd(IntPtr hwnd, out IView? view);
    }

    [ComImport, Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IView { }

    [ComImport, Guid("4CE81583-1E4C-4632-A621-07A53543148F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPinnedApps
    {
        void IsAppIdPinned();
        void PinAppId();
        void UnpinAppId();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsViewPinned(IView view);
        void PinView(IView view);
    }
}
