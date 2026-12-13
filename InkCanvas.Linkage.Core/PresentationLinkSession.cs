using System;

namespace InkCanvasLinkage.Core
{
    /// <summary>Normalizes polling and event notifications into one ordered session stream.</summary>
    public sealed class PresentationLinkSession
    {
        private string _documentId;

        private volatile PresentationLinkState _state = new PresentationLinkState(false, false, 0, 0);
        public PresentationLinkState State => _state;
        public event Action<PresentationLinkState> StateChanged;
        public event Action<PresentationLinkState> PresentationOpen;
        public event Action<PresentationLinkState> PresentationClose;
        public event Action<PresentationLinkState> SlideShowBegin;
        public event Action<PresentationLinkState> SlideShowEnd;
        public event Action<PresentationLinkState> SlideShowNextSlide;
        public event Action<bool> PPTConnectionChanged;
        public event Action<bool> SlideShowStateChanged;

        public void Update(bool connected, bool running, int page, PresentationMetadata metadata) =>
            Update(connected, running, page, metadata, null);

        /// <param name="sourceDocumentId">Stable document key. When set, identity no longer depends on the display name or a known total.</param>
        public void Update(bool connected, bool running, int page, PresentationMetadata metadata, string sourceDocumentId)
        {
            var old = State;
            running = connected && running && metadata != null;
            if (!connected) metadata = null;
            int total = metadata?.TotalSlides ?? 0;
            // total == 0 means unknown; never clamp a known page to an unknown total.
            page = total > 0 ? Math.Max(0, Math.Min(page, total)) : Math.Max(0, page);
            bool sameDocument = old.Presentation != null && metadata != null && (sourceDocumentId != null
                ? string.Equals(_documentId, sourceDocumentId, StringComparison.Ordinal)
                : string.Equals(old.Presentation.FullName, metadata.FullName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(old.Presentation.Name, metadata.Name, StringComparison.OrdinalIgnoreCase));
            var documentId = metadata == null ? Guid.Empty : sameDocument ? old.PresentationSessionId : Guid.NewGuid();
            _documentId = metadata == null ? null : sourceDocumentId;
            var showId = running ? (sameDocument && old.IsInSlideShow ? old.SlideShowSessionId : Guid.NewGuid()) : old.SlideShowSessionId;
            var next = new PresentationLinkState(connected, running, page, total, metadata, documentId, showId);
            if (old.IsConnected == connected && old.IsInSlideShow == running && old.CurrentSlide == page
                && old.TotalSlides == total && old.PresentationSessionId == documentId
                && old.Presentation?.Name == metadata?.Name
                && old.Presentation?.HasHiddenSlides == metadata?.HasHiddenSlides
                && old.Presentation?.HasAutoPlayTimings == metadata?.HasAutoPlayTimings) return;

            Publish(next, sourceDocumentId != null);
        }

        internal void Publish(PresentationLinkState next, bool notifyUnknownPage = false)
        {
            var old = State;
            bool sameDocument = next.Presentation != null && old.PresentationSessionId == next.PresentationSessionId;
            bool running = next.IsInSlideShow;
            _state = next;
            if (old.IsInSlideShow && (!running || !sameDocument)) SlideShowEnd?.Invoke(old);
            if (old.Presentation != null && !sameDocument) PresentationClose?.Invoke(old);
            if (old.IsConnected != next.IsConnected) PPTConnectionChanged?.Invoke(next.IsConnected);
            if (next.Presentation != null && !sameDocument) PresentationOpen?.Invoke(next);
            if (old.IsInSlideShow != running || (running && !sameDocument)) SlideShowStateChanged?.Invoke(running);
            if (running && (!old.IsInSlideShow || !sameDocument)) SlideShowBegin?.Invoke(next);
            else if (running && old.CurrentSlide != next.CurrentSlide && (next.CurrentSlide > 0 || notifyUnknownPage))
                SlideShowNextSlide?.Invoke(next);
            StateChanged?.Invoke(next);
        }
    }
}
