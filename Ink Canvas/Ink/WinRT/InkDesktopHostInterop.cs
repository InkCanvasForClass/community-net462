using System;
using System.Runtime.InteropServices;
using Vortice.DirectComposition;

namespace Ink_Canvas.Ink.WinRT
{
    [ComImport]
    [Guid("4ce7d875-a981-4140-a1ff-ad93258e8d59")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IInkDesktopHost
    {
        [PreserveSig]
        int QueueWorkItem([MarshalAs(UnmanagedType.Interface)] IInkHostWorkItem workItem);

        [PreserveSig]
        int CreateInkPresenter(
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object presenter);

        [PreserveSig]
        int CreateAndInitializeInkPresenter(
            IntPtr rootVisual,
            float width,
            float height,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object presenter);
    }

    [ComImport]
    [Guid("73f3c0d9-2e8b-48f3-895e-20cbd27b723b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IInkPresenterDesktop
    {
        // rootVisual/device take raw interface pointers (Vortice objects' NativePointer):
        // Vortice/SharpGen wrappers are not System.__ComObject RCWs, so marshaling them as
        // UnmanagedType.IUnknown would CCW the managed wrapper and the native QI for
        // IDCompositionVisual / IDCompositionDevice3 on that CCW fails with E_NOINTERFACE.
        [PreserveSig]
        int SetRootVisual(
            IntPtr rootVisual,
            IntPtr device);

        [PreserveSig]
        int SetCommitRequestHandler(
            [MarshalAs(UnmanagedType.Interface)] IInkCommitRequestHandler handler);

        [PreserveSig]
        int GetSize(out float width, out float height);

        [PreserveSig]
        int SetSize(float width, float height);

        [PreserveSig]
        int OnHighContrastChanged();
    }

    [ComImport]
    [ComVisible(true)]
    [Guid("ccda0a9a-1b78-4632-bb96-97800662e26c")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInkHostWorkItem
    {
        [PreserveSig]
        int Invoke();
    }

    [ComImport]
    [ComVisible(true)]
    [Guid("fabea3fc-b108-45b6-a9fc-8d08fa9f85cf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInkCommitRequestHandler
    {
        [PreserveSig]
        int OnCommitRequested();
    }

    // InkDesktopHost dispatches callbacks across apartments; Framework CCWs must expose agility explicitly.
    [ComImport]
    [ComVisible(true)]
    [Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject { }

    internal static class InkDesktopHostInterop
    {
        internal static readonly Guid ClsidInkDesktopHost =
            new Guid("062584A6-F830-4BDC-A4D2-0A10AB062B1D");

        internal static readonly Guid IidInkDesktopHost =
            new Guid("4ce7d875-a981-4140-a1ff-ad93258e8d59");

        internal static readonly Guid IidInkPresenterDesktop =
            new Guid("73f3c0d9-2e8b-48f3-895e-20cbd27b723b");

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(
            [In] ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IInkDesktopHost host);

        internal static IInkDesktopHost CreateHost()
        {
            var clsctxInprocServer = 0x1u;
            var clsid = ClsidInkDesktopHost;
            var iid = IidInkDesktopHost;
            var result = CoCreateInstance(
                ref clsid,
                IntPtr.Zero,
                clsctxInprocServer,
                ref iid,
                out var host);
            Marshal.ThrowExceptionForHR(result);
            return host;
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ManagedInkWorkItem : IInkHostWorkItem, IAgileObject
    {
        private readonly Func<int> _callback;

        internal ManagedInkWorkItem(Func<int> callback)
        {
            _callback = callback ?? throw new ArgumentNullException(nameof(callback));
        }

        public int Invoke()
        {
            try
            {
                return _callback();
            }
            catch (Exception ex)
            {
                return Marshal.GetHRForException(ex);
            }
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class InkCommitRequestHandler : IInkCommitRequestHandler, IAgileObject
    {
        private readonly IDCompositionDevice _compositionDevice;

        internal InkCommitRequestHandler(IDCompositionDevice compositionDevice)
        {
            _compositionDevice = compositionDevice ?? throw new ArgumentNullException(nameof(compositionDevice));
        }

        public int OnCommitRequested()
        {
            try
            {
                _compositionDevice.Commit().CheckError();
                return 0;
            }
            catch (Exception ex)
            {
                return Marshal.GetHRForException(ex);
            }
        }
    }
}
