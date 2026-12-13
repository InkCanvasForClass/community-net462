using InkCanvasLinkage.Core;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;

namespace Ink_Canvas.Helpers.CustomLinkage
{
    /// <summary>Capability names exchanged with external presentation apps.</summary>
    internal static class CustomLinkCapability
    {
        public const string CurrentPage = "currentPage";
        public const string TotalPages = "totalPages";
        public const string Next = "next";
        public const string Previous = "previous";
        public const string GoTo = "goTo";
        public const string StartShow = "startShow";
        public const string EndShow = "endShow";

        public static PresentationCapabilities ToFlags(IEnumerable<string> names)
        {
            var flags = PresentationCapabilities.None;
            if (names == null) return flags;
            foreach (var name in names)
            {
                switch (name)
                {
                    case CurrentPage: flags |= PresentationCapabilities.CurrentPage; break;
                    case TotalPages: flags |= PresentationCapabilities.TotalPages; break;
                    case Next: flags |= PresentationCapabilities.Next; break;
                    case Previous: flags |= PresentationCapabilities.Previous; break;
                    case GoTo: flags |= PresentationCapabilities.GoTo; break;
                    case StartShow: flags |= PresentationCapabilities.StartShow; break;
                    case EndShow: flags |= PresentationCapabilities.EndShow; break;
                }
            }
            return flags;
        }

        public static List<string> ToNames(PresentationCapabilities flags)
        {
            var names = new List<string>();
            if (flags.HasFlag(PresentationCapabilities.CurrentPage)) names.Add(CurrentPage);
            if (flags.HasFlag(PresentationCapabilities.TotalPages)) names.Add(TotalPages);
            if (flags.HasFlag(PresentationCapabilities.Next)) names.Add(Next);
            if (flags.HasFlag(PresentationCapabilities.Previous)) names.Add(Previous);
            if (flags.HasFlag(PresentationCapabilities.GoTo)) names.Add(GoTo);
            if (flags.HasFlag(PresentationCapabilities.StartShow)) names.Add(StartShow);
            if (flags.HasFlag(PresentationCapabilities.EndShow)) names.Add(EndShow);
            return names;
        }
    }

    internal sealed class CustomLinkMessage
    {
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("version")] public int? Version { get; set; }
        [JsonProperty("sourceId")] public string SourceId { get; set; }
        [JsonProperty("capabilities")] public List<string> Capabilities { get; set; }
        [JsonProperty("documentId")] public string DocumentId { get; set; }
        [JsonProperty("documentName")] public string DocumentName { get; set; }
        [JsonProperty("isPresenting")] public bool? IsPresenting { get; set; }
        [JsonProperty("currentPage")] public int? CurrentPage { get; set; }
        [JsonProperty("totalPages")] public int? TotalPages { get; set; }
        [JsonProperty("requestId")] public string RequestId { get; set; }
        [JsonProperty("command")] public string Command { get; set; }
        [JsonProperty("page")] public int? Page { get; set; }
        [JsonProperty("ok")] public bool? Ok { get; set; }
        [JsonProperty("error")] public string Error { get; set; }
    }
}
