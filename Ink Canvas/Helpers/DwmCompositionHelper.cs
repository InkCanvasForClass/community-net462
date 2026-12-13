using System;
using System.Runtime.InteropServices;

namespace Ink_Canvas.Helpers
{
    public static class DwmCompositionHelper
    {
        private const string LibraryName = "dwmapi.dll";

        [DllImport(LibraryName, ExactSpelling = true)]
        private static extern int DwmIsCompositionEnabled(out bool pfEnabled);

        public static bool IsCompositionEnabled()
        {
            try
            {
                return DwmIsCompositionEnabled(out var enabled) == 0 && enabled;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }
    }
}
