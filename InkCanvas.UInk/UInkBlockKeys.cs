using System;
using System.Collections.Generic;
using InkUInk.Model;
using InkUInk.MsgPack;

namespace InkUInk
{
    internal static class UInkBlockKeys
    {
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["1"] = "type name explanation devices workspaces extra",
            ["1/devices"] = "guid deviceType name x y width height hardware parentDeviceGuid zIndex extra",
            ["1/devices/hardware"] = "name id physicalWidth physicalHeight scaleFactor",
            ["1/workspaces"] = "guid workspaceType name parentWorkspaceGuid hostId currentPageIndex extra",
            ["2"] = "type workspaceGuid deviceGuid pageGuid pageIndex pageNumber layerIndex layerNumber viewport background pageState pageKind binding slideId extra",
            ["2/viewport"] = "x y scale",
            ["2/background"] = "color pattern",
            ["2/background/color"] = "fallback space components",
            ["3"] = "type contentId undoId inkType color opacity texture points nib cap renderOnlyWhenLatest extra",
            ["3/color"] = "fallback space components",
            ["3/points"] = "x y width color opacity",
            ["3/points/color"] = "fallback space components",
            ["3/nib"] = "shape aspect orientation",
            ["4"] = "type contentId undoId path mimeType width height transform opacity fit crop pageCount pageIndex autoplay loop volume startTime playbackRate extra",
            ["4/crop"] = "x y width height",
            ["5"] = "type contentId undoId shapeType geometry stroke fill object renderOnlyWhenLatest extra",
            ["5/geometry"] = "points centerX centerY width height rotation cornerRadiusX cornerRadiusY size radius",
            ["5/geometry/points"] = "x y",
            ["5/stroke"] = "color opacity width dashArray dashOffset lineCap lineJoin startMarker endMarker",
            ["5/stroke/color"] = "fallback space components",
            ["5/fill"] = "fillType color opacity",
            ["5/fill/color"] = "fallback space components",
            ["5/object"] = "id revision preset partCount transform construction ref partIndex",
            ["6"] = "type contentId undoId extra"
        };

        internal static bool HasDuplicateKnownKey(object value, out bool isCanvas)
        {
            isCanvas = false;
            if (!(value is MsgPackMap map)) return false;
            int? type = UInkValues.Int32(map, "type");
            isCanvas = type == UInkTypeId.Canvas;
            if (map.Duplicates != null && map.Duplicates.TryGetValue("type", out var types))
            {
                foreach (object item in types)
                    if (UInkValues.TryGetLong(item, out long id) && id == UInkTypeId.Canvas) isCanvas = true;
                return true;
            }

            return type.HasValue && HasDuplicate(map, type.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static bool HasDuplicate(object value, string path)
        {
            if (!Known.TryGetValue(path, out string keys)) return false;
            if (value is List<object> items)
            {
                foreach (object item in items)
                    if (HasDuplicate(item, path)) return true;
            }
            else if (value is MsgPackMap map)
            {
                foreach (string key in keys.Split(' '))
                {
                    if (map.Duplicates != null && map.Duplicates.ContainsKey(key)) return true;
                    if (map.TryGetValue(key, out var field) && (field is MsgPackMap || field is List<object>) && HasDuplicate(field, path + "/" + key))
                        return true;
                }
            }
            return false;
        }
    }
}
