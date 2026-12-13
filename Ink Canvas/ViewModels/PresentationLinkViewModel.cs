using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InkCanvasLinkage.Core;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Threading;

namespace Ink_Canvas.ViewModels
{
    public sealed class PresentationPreviewItem
    {
        public int SlideNumber { get; set; }
        public System.Windows.Media.Imaging.BitmapImage Thumbnail { get; set; }
    }

    public sealed partial class PresentationLinkViewModel : ObservableObject, IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly Action<Exception> _error;
        private readonly IPresentationLinkHost _host;
        private readonly object _gate = new object();
        private Task _tail = Task.CompletedTask;
        private int _generation;
        private readonly AsyncLocal<int?> _operationGeneration = new AsyncLocal<int?>();
        private IPresentationLinkSource _source;
        private Action _detachSource;
        private PresentationLinkState _state = new PresentationLinkState(false, false, 0, 0);
        private PresentationCapabilities _capabilities;
        private IList<PresentationPreviewItem> _previewItems;
        private bool _ownsSource;
        private readonly SemaphoreSlim _commandGate = new SemaphoreSlim(1, 1);

        public PresentationLinkViewModel(Dispatcher dispatcher, Action<Exception> error, IPresentationLinkHost host = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _error = error;
            _host = host;
            PreviousCommand = new AsyncRelayCommand(() => NavigateRelativeAsync(false), () => IsConnected && IsInSlideShow && CanNavigatePrevious);
            NextCommand = new AsyncRelayCommand(() => NavigateRelativeAsync(true), () => IsConnected && IsInSlideShow && CanNavigateNext);
            NavigateCommand = new AsyncRelayCommand<int>(async page =>
            {
                var state = _source?.State;
                int generation = Generation;
                await NavigateToSlideAsync(page);
                if (IsCurrentSession(state, generation, true)) CollapsePreview();
            },
                page => IsConnected && page > 0 && CanGoTo && (TotalSlides <= 0 || page <= TotalSlides));
            ShowNavigationCommand = new AsyncRelayCommand<int>(ShowNavigationAsync, _ => CanOpenPageNavigation);
            StartSlideShowCommand = new AsyncRelayCommand(() => RunSourceAsync(source => source.TryStartSlideShow()),
                () => IsConnected && !IsInSlideShow && CanStartShow);
            EndSlideShowCommand = new AsyncRelayCommand(() => RunSourceAsync(source => source.TryEndSlideShow(), true,
                _ => _host?.BeforeEndSlideShowAsync() ?? Task.CompletedTask), () => IsConnected && IsInSlideShow && CanEndShow);
            ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => HasSource);
        }

        public PresentationLinkState State => _state;
        public int CurrentSlide => _state.CurrentSlide;
        public int TotalSlides => _state.TotalSlides;
        public bool IsConnected => _state.IsConnected;
        public bool IsInSlideShow => _state.IsInSlideShow;
        public PresentationMetadata Presentation => _state.Presentation;
        public PresentationCapabilities Capabilities => _capabilities;
        public bool HasCurrentPage => Capabilities.HasFlag(PresentationCapabilities.CurrentPage);
        public bool HasTotalPages => Capabilities.HasFlag(PresentationCapabilities.TotalPages) && TotalSlides > 0;
        public bool CanNavigateNext => Capabilities.HasFlag(PresentationCapabilities.Next);
        public bool CanNavigatePrevious => Capabilities.HasFlag(PresentationCapabilities.Previous);
        public bool CanGoTo => Capabilities.HasFlag(PresentationCapabilities.GoTo);
        public bool CanStartShow => Capabilities.HasFlag(PresentationCapabilities.StartShow);
        public bool CanEndShow => Capabilities.HasFlag(PresentationCapabilities.EndShow);
        public string CurrentSlideText => CurrentSlide > 0 ? CurrentSlide.ToString() : "?";
        public string TotalSlidesText => TotalSlides > 0 ? $"/ {TotalSlides}" : string.Empty;
        public IList<PresentationPreviewItem> PreviewItems { get => _previewItems; private set => SetProperty(ref _previewItems, value); }
        public IAsyncRelayCommand PreviousCommand { get; }
        public IAsyncRelayCommand NextCommand { get; }
        public IAsyncRelayCommand<int> NavigateCommand { get; }
        public IAsyncRelayCommand<int> ShowNavigationCommand { get; }
        public IAsyncRelayCommand StartSlideShowCommand { get; }
        public IAsyncRelayCommand EndSlideShowCommand { get; }
        public IAsyncRelayCommand ReloadCommand { get; }
        internal IPresentationLinkSource Source => _source;
        private IPresentationLinkSource CommandSource => _source is FirstConnectedPresentationLinkSource sources ? sources.ActiveSource : _source;
        public bool HasSource => _source is FirstConnectedPresentationLinkSource sources ? sources.HasSources : _source != null;
        public int Generation => _generation;
        public bool IsCurrentOperation => !_operationGeneration.Value.HasValue || _operationGeneration.Value == _generation;
        public Task WhenIdle { get { lock (_gate) return _tail; } }

        public event Func<PresentationLinkState, Task> PresentationOpened;
        public event Func<PresentationLinkState, Task> PresentationClosed;
        public event Func<PresentationLinkState, Task> SlideShowStarted;
        public event Func<PresentationLinkState, Task> SlideChanged;
        public event Func<PresentationLinkState, Task> SlideShowEnded;
        public event Func<bool, Task> ConnectionChanged;
        public event Func<bool, Task> SlideShowStateChanged;
        public event Action SourceChanged;

        /// <summary>Observe a source. Use InitializeSource when this ViewModel owns its lifetime.</summary>
        public void Attach(IPresentationLinkSource source)
        {
            if (source != null && ReferenceEquals(source, _source)) return;
            if (_ownsSource) ReleaseSource();
            int generation;
            lock (_gate) generation = ++_generation;
            _detachSource?.Invoke();
            _detachSource = null;
            _source = source;
            _skipAnimationsWhenNavigating = source?.SkipAnimationsWhenNavigating == true;
            ResetPreviewCache();
            Apply(source?.State ?? new PresentationLinkState(false, false, 0, 0), source?.Capabilities ?? PresentationCapabilities.None);
            if (source == null) { SourceChanged?.Invoke(); return; }
            // Capture subscription identity too: an event already in flight can outlive unsubscription.
            void ApplyQueued(PresentationLinkState state, Func<Task> after = null)
            {
                // The active source can change before the dispatcher processes this state.
                var capabilities = source.Capabilities;
                Enqueue(() =>
                {
                    Apply(state, capabilities);
                    return after?.Invoke() ?? Task.CompletedTask;
                }, generation);
            }

            Action<PresentationLinkState> changed = state => ApplyQueued(state);
            Action<PresentationLinkState> opened = state => ApplyQueued(state, async () =>
            {
                await Invoke(PresentationOpened, state);
                if (IsCurrentSession(state)) _ = NotifyPresentationOpenedAsync(state);
            });
            Action<PresentationLinkState> closed = state => Enqueue(() => Invoke(PresentationClosed, state), generation);
            Action<PresentationLinkState> began = state => ApplyQueued(state, async () =>
            {
                await Invoke(SlideShowStarted, state);
                await NavigateOnSlideShowBeginAsync(state);
            });
            Action<PresentationLinkState> slide = state => ApplyQueued(state, () => Invoke(SlideChanged, state));
            Action<PresentationLinkState> ended = state => ApplyQueued(
                new PresentationLinkState(state.IsConnected, false, state.CurrentSlide, state.TotalSlides,
                    state.Presentation, state.PresentationSessionId, state.SlideShowSessionId),
                () => Invoke(SlideShowEnded, state));
            Action<bool> connection = value => Enqueue(() => Invoke(ConnectionChanged, value), generation);
            Action<bool> showState = value => Enqueue(() => Invoke(SlideShowStateChanged, value), generation);
            source.StateChanged += changed;
            source.PresentationOpen += opened;
            source.PresentationClose += closed;
            source.SlideShowBegin += began;
            source.SlideShowNextSlide += slide;
            source.SlideShowEnd += ended;
            source.PPTConnectionChanged += connection;
            source.SlideShowStateChanged += showState;
            _detachSource = () =>
            {
                source.StateChanged -= changed;
                source.PresentationOpen -= opened;
                source.PresentationClose -= closed;
                source.SlideShowBegin -= began;
                source.SlideShowNextSlide -= slide;
                source.SlideShowEnd -= ended;
                source.PPTConnectionChanged -= connection;
                source.SlideShowStateChanged -= showState;
            };
            SourceChanged?.Invoke();
        }

        private void Enqueue(Func<Task> work, int generation)
        {
            Task previous;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (generation != _generation) return;
                previous = _tail;
                _tail = completion.Task;
            }
            _dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await previous;
                    if (generation != _generation) return;
                    _operationGeneration.Value = generation;
                    await work();
                }
                catch (Exception ex) { _error?.Invoke(ex); }
                finally { completion.TrySetResult(true); }
            }));
        }

        private void Apply(PresentationLinkState state, PresentationCapabilities capabilities)
        {
            if (_state.PresentationSessionId != state.PresentationSessionId || _state.TotalSlides != state.TotalSlides
                || (_state.IsInSlideShow && !state.IsInSlideShow) || !state.IsConnected)
                ResetPreviewCache();
            _state = state;
            _capabilities = state.IsConnected ? capabilities : PresentationCapabilities.None;
            foreach (string property in new[] { nameof(State), nameof(CurrentSlide), nameof(TotalSlides), nameof(IsConnected),
                nameof(IsInSlideShow), nameof(Presentation), nameof(Capabilities), nameof(CurrentSlideText), nameof(TotalSlidesText),
                nameof(HasSource), nameof(HasCurrentPage), nameof(HasTotalPages), nameof(CanNavigateNext), nameof(CanNavigatePrevious),
                nameof(CanGoTo), nameof(CanStartShow), nameof(CanEndShow) })
                OnPropertyChanged(property);
            NotifyNavigationVisibility();
            PreviousCommand.NotifyCanExecuteChanged(); NextCommand.NotifyCanExecuteChanged();
            NavigateCommand.NotifyCanExecuteChanged(); ShowNavigationCommand.NotifyCanExecuteChanged();
            StartSlideShowCommand.NotifyCanExecuteChanged(); EndSlideShowCommand.NotifyCanExecuteChanged(); ReloadCommand.NotifyCanExecuteChanged();
        }

        private async Task Invoke<T>(Func<T, Task> handlers, T value)
        {
            if (handlers == null) return;
            foreach (Func<T, Task> handler in handlers.GetInvocationList())
            {
                if (!IsCurrentOperation) return;
                await handler(value);
            }
        }
        public void Dispose()
        {
            if (_ownsSource) ReleaseSource();
            else Attach(null);
        }
    }
}
