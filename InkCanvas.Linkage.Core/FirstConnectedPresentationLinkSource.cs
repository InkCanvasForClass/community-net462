using System;
using System.Collections.Generic;
using System.Linq;

namespace InkCanvasLinkage.Core
{
    /// <summary>Monitors enabled sources and keeps the earliest connected source until it disconnects.</summary>
    /// <remarks>The host serializes source replacement, start, stop and disposal. State updates may arrive on any thread.</remarks>
    public sealed class FirstConnectedPresentationLinkSource : IPresentationLinkSource
    {
        private static readonly PresentationLinkState Disconnected = new PresentationLinkState(false, false, 0, 0);
        private readonly object _gate = new object();
        private readonly List<Registration> _sources = new List<Registration>();
        private readonly PresentationLinkSession _session = new PresentationLinkSession();
        private readonly Action<string, PresentationLogLevel> _log;
        private volatile IPresentationLinkSource _activeSource;
        private volatile bool _hasSources;
        private bool _monitoring;
        private long _connectionOrder;

        public FirstConnectedPresentationLinkSource(Action<string, PresentationLogLevel> log = null)
        {
            _log = log;
            _session.StateChanged += state => StateChanged?.Invoke(state);
            _session.SlideShowBegin += state => SlideShowBegin?.Invoke(state);
            _session.SlideShowNextSlide += state => SlideShowNextSlide?.Invoke(state);
            _session.SlideShowEnd += state => SlideShowEnd?.Invoke(state);
            _session.PresentationOpen += state => PresentationOpen?.Invoke(state);
            _session.PresentationClose += state => PresentationClose?.Invoke(state);
            _session.PPTConnectionChanged += connected => PPTConnectionChanged?.Invoke(connected);
            _session.SlideShowStateChanged += running => SlideShowStateChanged?.Invoke(running);
        }

        public event Action<PresentationLinkState> StateChanged;
        public event Action<PresentationLinkState> SlideShowBegin;
        public event Action<PresentationLinkState> SlideShowNextSlide;
        public event Action<PresentationLinkState> SlideShowEnd;
        public event Action<PresentationLinkState> PresentationOpen;
        public event Action<PresentationLinkState> PresentationClose;
        public event Action<bool> PPTConnectionChanged;
        public event Action<bool> SlideShowStateChanged;

        public IPresentationLinkSource ActiveSource => _activeSource;
        public bool HasSources => _hasSources;
        public PresentationLinkState State => _session.State;
        public PresentationCapabilities Capabilities => ActiveSource?.Capabilities ?? PresentationCapabilities.None;
        public bool IsConnected => State.IsConnected;
        public bool IsInSlideShow => State.IsInSlideShow;
        public int SlidesCount => State.TotalSlides;
        public bool IsSupportWPS { get => ActiveSource?.IsSupportWPS == true; set { var source = ActiveSource; if (source != null) source.IsSupportWPS = value; } }
        public bool SkipAnimationsWhenNavigating { get => ActiveSource?.SkipAnimationsWhenNavigating == true; set { var source = ActiveSource; if (source != null) source.SkipAnimationsWhenNavigating = value; } }

        /// <summary>Replaces enabled sources, retaining existing connections and taking ownership of new sources.</summary>
        public void SetSources(params IPresentationLinkSource[] sources)
        {
            Registration[] removed;
            var added = new List<Registration>();
            bool monitoring;
            lock (_gate)
            {
                monitoring = _monitoring;
                removed = _sources.Where(entry => !sources.Any(source => ReferenceEquals(source, entry.Source))).ToArray();
                foreach (var entry in removed)
                {
                    _sources.Remove(entry);
                    entry.Source.StateChanged -= entry.OnStateChanged;
                }
                foreach (var source in sources)
                {
                    if (source == null || _sources.Any(entry => ReferenceEquals(entry.Source, source))) continue;
                    var entry = new Registration(source);
                    entry.OnStateChanged = state => Observe(entry, state);
                    _sources.Add(entry);
                    source.StateChanged += entry.OnStateChanged;
                    added.Add(entry);
                    if (monitoring) RecordState(entry, source.State);
                }
                _hasSources = _sources.Count != 0;
                if (removed.Length != 0 || added.Count != 0) RefreshSelection(true);
            }

            foreach (var entry in removed)
            {
                if (monitoring) Run(entry.Source, source => source.StopMonitoring());
                Run(entry.Source, source => source.Dispose());
            }
            if (monitoring)
                foreach (var entry in added) Run(entry.Source, source => source.StartMonitoring());
        }

        private void Observe(Registration entry, PresentationLinkState state)
        {
            lock (_gate)
            {
                if (!_monitoring || !_sources.Contains(entry)) return;
                bool connectionChanged = entry.State.IsConnected != state.IsConnected;
                RecordState(entry, state);
                RefreshSelection(connectionChanged);
            }
        }

        private void RecordState(Registration entry, PresentationLinkState state)
        {
            if (state.IsConnected && !entry.State.IsConnected) entry.ConnectionOrder = ++_connectionOrder;
            entry.State = state;
        }

        private void RefreshSelection(bool connectionsChanged)
        {
            var first = _sources.Where(entry => entry.State.IsConnected).OrderBy(entry => entry.ConnectionOrder).FirstOrDefault();
            if (!ReferenceEquals(_activeSource, first?.Source))
            {
                // Finish the old session before publishing the waiting source's latest snapshot.
                _activeSource = null;
                if (State.IsConnected)
                {
                    _session.Publish(Disconnected);
                    if (first == null) return;
                }
                _activeSource = first?.Source;
            }
            if (first != null && !ReferenceEquals(State, first.State))
                _session.Publish(first.State, notifyUnknownPage: first.Source is not Sources.PresentationLinkSource);
            else if (connectionsChanged)
                StateChanged?.Invoke(State);
        }

        public void StartMonitoring()
        {
            Registration[] entries;
            lock (_gate)
            {
                if (_monitoring) return;
                _monitoring = true;
                entries = _sources.ToArray();
                foreach (var entry in entries) RecordState(entry, entry.Source.State);
                RefreshSelection(false);
            }
            foreach (var entry in entries) Run(entry.Source, source => source.StartMonitoring());
        }

        public void StopMonitoring(bool isShutdown = false)
        {
            Registration[] entries;
            lock (_gate)
            {
                if (!_monitoring) return;
                _monitoring = false;
                entries = _sources.ToArray();
                foreach (var entry in entries) entry.State = Disconnected;
                RefreshSelection(true);
            }
            foreach (var entry in entries) Run(entry.Source, source => source.StopMonitoring(isShutdown));
        }

        public void ReloadConnection()
        {
            var active = ActiveSource;
            if (active != null) { active.ReloadConnection(); return; }
            Registration[] entries;
            lock (_gate) entries = _sources.ToArray();
            foreach (var entry in entries) Run(entry.Source, source => source.ReloadConnection());
        }

        public void Dispose()
        {
            StopMonitoring();
            SetSources();
        }

        private void Run(IPresentationLinkSource source, Action<IPresentationLinkSource> action)
        {
            try { action(source); }
            catch (Exception ex) { _log?.Invoke(ex.ToString(), PresentationLogLevel.Error); }
        }

        public PresentationMetadata GetPresentationMetadata() => State.Presentation;
        public int GetCurrentSlideNumber() => State.CurrentSlide;
        public string GetPresentationName() => State.Presentation?.Name ?? string.Empty;
        public bool TryShowSlideNavigation() => ActiveSource?.TryShowSlideNavigation() == true;
        public IReadOnlyList<PresentationThumbnail> ExportSlideThumbnails(int width, int height) =>
            ActiveSource?.ExportSlideThumbnails(width, height) ?? new PresentationThumbnail[0];
        public PresentationSmartRegions GetSmartRegions() => ActiveSource?.GetSmartRegions() ?? new PresentationSmartRegions();
        public bool TryUnhideHiddenSlides() => ActiveSource?.TryUnhideHiddenSlides() == true;
        public bool TryDisableAutoPlayTimings() => ActiveSource?.TryDisableAutoPlayTimings() == true;
        public bool SetEnhancedMonitoring(bool enabled, bool isShutdown = false) => ActiveSource?.SetEnhancedMonitoring(enabled, isShutdown) == true;
        public bool TryStartSlideShow() => ActiveSource?.TryStartSlideShow() == true;
        public bool TryEndSlideShow() => ActiveSource?.TryEndSlideShow() == true;
        public bool TryNavigateToSlide(int slideNumber) => ActiveSource?.TryNavigateToSlide(slideNumber) == true;
        public bool TryNavigateNext() => ActiveSource?.TryNavigateNext() == true;
        public bool TryNavigatePrevious() => ActiveSource?.TryNavigatePrevious() == true;

        private sealed class Registration
        {
            public Registration(IPresentationLinkSource source) { Source = source; }
            public IPresentationLinkSource Source { get; }
            public Action<PresentationLinkState> OnStateChanged { get; set; }
            public PresentationLinkState State { get; set; } = Disconnected;
            public long ConnectionOrder { get; set; }
        }
    }
}
