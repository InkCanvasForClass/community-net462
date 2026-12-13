using InkCanvasLinkage.Core;
using System;
using System.Threading.Tasks;

namespace Ink_Canvas.ViewModels
{
    public sealed partial class PresentationLinkViewModel
    {
        public void InitializeSource(IPresentationLinkSource source, PresentationLinkOptions options = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (ReferenceEquals(source, _source)) return;
            ReleaseSource();
            try
            {
                if (options != null)
                {
                    source.IsSupportWPS = options.SupportWps;
                    source.SkipAnimationsWhenNavigating = options.SkipAnimations;
                }
                Attach(source);
                _ownsSource = true;
            }
            catch
            {
                try { if (ReferenceEquals(source, _source)) Attach(null); }
                finally { source.Dispose(); }
                throw;
            }
        }

        public void ReleaseSource(bool isShutdown = false)
        {
            var old = _source;
            _ownsSource = false;
            try { Attach(null); }
            finally
            {
                // A failed stop must not skip disposal of COM/IPC resources.
                try { old?.StopMonitoring(isShutdown); }
                catch (Exception ex) { _error?.Invoke(ex); }
                finally
                {
                    try { old?.Dispose(); }
                    catch (Exception ex) { _error?.Invoke(ex); }
                }
            }
        }

        public bool IsSupportWPS
        {
            get => _source?.IsSupportWPS == true;
            set { if (_source != null) _source.IsSupportWPS = value; }
        }
        private bool _skipAnimationsWhenNavigating;
        public bool SkipAnimationsWhenNavigating
        {
            get => _source is FirstConnectedPresentationLinkSource ? CommandSource?.SkipAnimationsWhenNavigating == true : _skipAnimationsWhenNavigating;
            set
            {
                if (_source != null) _source.SkipAnimationsWhenNavigating = value;
                _skipAnimationsWhenNavigating = value;
            }
        }

        public void StartMonitoring() => _source?.StartMonitoring();
        public void StopMonitoring(bool isShutdown = false) => _source?.StopMonitoring(isShutdown);
        public bool SetEnhancedMonitoring(bool enabled, bool isShutdown = false) =>
            _source?.SetEnhancedMonitoring(enabled, isShutdown) == true;
        public PresentationSmartRegions GetSmartRegions() =>
            Capabilities.HasFlag(PresentationCapabilities.SmartRegions) ? _source.GetSmartRegions() : new PresentationSmartRegions();
        public Task<bool> UnhideHiddenSlidesAsync() => Capabilities.HasFlag(PresentationCapabilities.HiddenSlides)
            ? RunSourceAsync(source => source.TryUnhideHiddenSlides()) : Task.FromResult(false);
        public Task<bool> DisableAutoPlayTimingsAsync() => Capabilities.HasFlag(PresentationCapabilities.AutoPlayTimings)
            ? RunSourceAsync(source => source.TryDisableAutoPlayTimings()) : Task.FromResult(false);

        public bool IsCurrentSession(PresentationLinkState state, int? generation = null, bool includeSlideShow = false) =>
            state != null && IsCurrentOperation && (!generation.HasValue || generation == Generation)
            && state.PresentationSessionId != Guid.Empty && _source?.State.PresentationSessionId == state.PresentationSessionId
            && (!includeSlideShow || _source.State.SlideShowSessionId == state.SlideShowSessionId);

        public Task<bool> NavigateToSlideAsync(int page)
        {
            int total = _source?.State.TotalSlides ?? 0;
            return page > 0 && CanGoTo && (total <= 0 || page <= total)
                ? RunSourceAsync(source => source.TryNavigateToSlide(page)) : Task.FromResult(false);
        }

        private async Task NavigateRelativeAsync(bool next)
        {
            await RunSourceAsync(source => next ? source.TryNavigateNext() : source.TryNavigatePrevious(), true,
                state => { _host?.BeforeNavigate(state); return Task.CompletedTask; },
                succeeded => _host?.NavigationCompleted(succeeded, SkipAnimationsWhenNavigating));
        }

        private async Task ReloadAsync()
        {
            var source = _source;
            int generation = Generation;
            if (source == null) return;
            try
            {
                await _commandGate.WaitAsync();
                try
                {
                    await Task.Run(() =>
                    {
                        if (generation != Generation || !ReferenceEquals(source, _source)) return;
                        source.ReloadConnection();
                        source.StartMonitoring();
                    });
                }
                finally { _commandGate.Release(); }
                if (_host != null)
                {
                    await Task.Delay(800);
                    if (generation == Generation && ReferenceEquals(source, _source))
                        _host.ConnectionCheckCompleted(IsConnected);
                }
            }
            catch (Exception ex) { _error?.Invoke(ex); }
        }

        private async Task<bool> RunSourceAsync(Func<IPresentationLinkSource, bool> operation, bool requireSlideShow = false,
            Func<PresentationLinkState, Task> before = null, Action<bool> completed = null)
        {
            // Pin the actual backend so a queued command cannot land on its replacement.
            var source = CommandSource;
            var state = _source is FirstConnectedPresentationLinkSource ? State : source?.State;
            int generation = Generation;
            if (source == null || state?.IsConnected != true || (requireSlideShow && !state.IsInSlideShow)) return false;
            try
            {
                await _commandGate.WaitAsync();
                try
                {
                    var latest = source.State;
                    if (!IsCurrentSession(state, generation, true) || !ReferenceEquals(source, CommandSource)
                        || latest.PresentationSessionId != state.PresentationSessionId
                        || latest.SlideShowSessionId != state.SlideShowSessionId
                        || (requireSlideShow && !latest.IsInSlideShow)) return false;
                    state = latest;
                    if (before != null) await before(state);
                    bool result = await Task.Run(() => IsCurrentSession(state, generation, true)
                        && ReferenceEquals(source, CommandSource) && (!requireSlideShow || source.State.IsInSlideShow) && operation(source));
                    if (generation != Generation || !ReferenceEquals(source, CommandSource)) return false;
                    if (source.State.PresentationSessionId != state.PresentationSessionId) return false;
                    if (source.State.SlideShowSessionId == state.SlideShowSessionId) completed?.Invoke(result);
                    if (!result) _error?.Invoke(new InvalidOperationException("Presentation operation failed."));
                    return result;
                }
                finally { _commandGate.Release(); }
            }
            catch (Exception ex) { _error?.Invoke(ex); return false; }
        }
    }
}
