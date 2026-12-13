using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using InkUInk;
using InkUInk.Model;

namespace Ink_Canvas
{
    /// <summary>
    /// UInk 1.1：导出当前场景副本，或将文件导入画布和白板。
    /// </summary>
    public partial class MainWindow
    {
        public const string UInkFileExtension = ".uink";
        private UInkBackground[] uinkPageBackgrounds = new UInkBackground[101];

        /// <summary>收集当前场景的全部页面（白板多页 / PPT 每页 / 单页批注）。</summary>
        private List<StrokeCollection> CollectUInkPages(out int currentPageIndex, out int workspaceType, out string workspaceName)
        {
            var pages = new List<StrokeCollection>();
            currentPageIndex = 0;

            // PPT 放映：每张幻灯片一页，按 pageIndex 绑定（binding = 1）。
            if (currentMode == 0 && IsInPPTPresentationMode && PresentationLink?.IsConnected == true
                && _currentSlideShowPosition > 0)
            {
                workspaceType = UInkWorkspaceType.Presentation;
                workspaceName = "Presentation";

                int totalSlides = GetPresentationExportPageCount();
                // shortcut: UInk renumbers sparse indexes; lift the dense export cap if bindings can preserve gaps.
                const int MaxUInkPresentationPages = 1000;
                if (totalSlides > MaxUInkPresentationPages)
                    throw new InvalidOperationException($"UInk presentation export supports at most {MaxUInkPresentationPages} pages.");

                int currentSlide = _currentSlideShowPosition;
                currentPageIndex = currentSlide - 1;

                for (int i = 1; i <= totalSlides; i++)
                {
                    if (i == currentSlide)
                    {
                        pages.Add(inkCanvas.Strokes.Clone());
                        continue;
                    }

                    var slideStrokes = _singlePPTInkManager?.LoadSlideStrokes(i);
                    pages.Add(slideStrokes ?? new StrokeCollection());
                }

                return pages;
            }

            // 白板：多页时逐页收集，当前页取画布内容，其余从历史恢复。
            if (currentMode != 0 && WhiteboardTotalCount > 1)
            {
                workspaceType = UInkWorkspaceType.Whiteboard;
                workspaceName = "Whiteboard";
                currentPageIndex = Math.Max(0, Math.Min(WhiteboardTotalCount - 1, CurrentWhiteboardIndex - 1));

                for (int i = 1; i <= WhiteboardTotalCount; i++)
                {
                    if (i == CurrentWhiteboardIndex)
                    {
                        pages.Add(inkCanvas.Strokes.Clone());
                    }
                    else if (TimeMachineHistories[i] != null)
                    {
                        pages.Add(ApplyHistoriesToNewStrokeCollection(TimeMachineHistories[i]));
                    }
                    else
                    {
                        pages.Add(new StrokeCollection());
                    }
                }

                return pages;
            }

            // 单页：屏幕批注或单页白板。
            workspaceType = currentMode == 0 ? UInkWorkspaceType.ScreenAnnotation : UInkWorkspaceType.Whiteboard;
            workspaceName = currentMode == 0 ? "Annotation" : "Whiteboard";
            pages.Add(inkCanvas.Strokes.Clone());
            return pages;
        }

        private UInkDocument BuildCurrentUInkDocument()
        {
            int currentPageIndex;
            int workspaceType;
            string workspaceName;
            var pages = CollectUInkPages(out currentPageIndex, out workspaceType, out workspaceName);

            double dpiScale = VisualTreeHelper.GetDpi(inkCanvas).DpiScaleX;

            var options = new UInkBuildOptions
            {
                WorkspaceType = workspaceType,
                WorkspaceName = workspaceName,
                CurrentPageIndex = currentPageIndex,
                DpiScale = dpiScale,
                Backgrounds = currentMode == 0
                    ? (workspaceType == UInkWorkspaceType.Presentation ? null : new[] { uinkPageBackgrounds[0] })
                    : new ArraySegment<UInkBackground>(uinkPageBackgrounds, 1, pages.Count).ToArray(),
                ScreenWidth = (int)Math.Round(SystemParameters.PrimaryScreenWidth * dpiScale),
                ScreenHeight = (int)Math.Round(SystemParameters.PrimaryScreenHeight * dpiScale)
            };

            return UInkStrokeConverter.Build(pages, options);
        }

        /// <summary>导出当前场景的独立副本，不覆盖已有 UInk 文件。</summary>
        private void ExportUInkTo(string path)
        {
            if (File.Exists(path))
                path = Path.ChangeExtension(path, null) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + UInkFileExtension;

            var document = BuildCurrentUInkDocument();

            // 默认按完整内容写出；写出前的字段校正由 UInkNormalizer 完成，
            // 被修正或丢弃的内容通过 Warnings 反馈，避免静默丢数据。
            var options = new UInkWriteOptions { Overwrite = false };
            UInkWriter.WriteFile(document, path, options);

            foreach (string warning in options.Warnings)
            {
                LogHelper.WriteLogToFile("UInk 导出 | " + warning, LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 打开 .uink 文件。多页文件追加到白板并定位到初始页。
        /// </summary>
        public bool OpenUInkFile(string path)
        {
            if (TryBlockFrozenPageMutation(MainWindowStrings.Main_Freeze_Action_OpenInkFile)) return false;

            UInkDocument document;
            try
            {
                document = UInkReader.ReadFile(path);
            }
            catch (UInkFormatException ex)
            {
                ShowNotification("不是有效的 UInk 1.1 文件：" + ex.Message);
                return false;
            }

            // 未绑定到演示文稿时，按普通页面打开，包括无法绑定的保留页。
            var visiblePages = document.Pages;

            if (visiblePages.Count == 0)
            {
                ShowNotification("UInk 文件里没有可显示的页面");
                return false;
            }

            var first = visiblePages[0];
            var workspace = document.GetWorkspace(first.WorkspaceGuid);
            int workspacePages = visiblePages.TakeWhile(page => string.Equals(page.WorkspaceGuid, first.WorkspaceGuid,
                StringComparison.OrdinalIgnoreCase)).Count();
            int initialPage = 0;
            if (workspace != null)
            {
                if (workspace.CurrentPageIndex < (uint)workspacePages) initialPage = (int)workspace.CurrentPageIndex;
                else document.Warnings.Add("UInk 的当前页索引无效，已显示第一页（HEXT-10）");
            }

            UInkResourceArchive resources = null;
            var warnings = new HashSet<string>();
            try { resources = UInkResourceArchive.Open(path + ".extra"); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                warnings.Add("无法读取 UInk 资源包：" + ex.Message);
            }
            var histories = new List<TimeMachineHistory[]>(visiblePages.Count);
            double dpi = VisualTreeHelper.GetDpi(inkCanvas).DpiScaleX;
            using (resources)
            {
                foreach (var page in visiblePages)
                {
                    var groups = new List<StrokeCollection>();
                    UInkStrokeConverter.ToStrokeCollection(page, out string warning, dpi, resources, groups);
                    if (warning != null) warnings.Add(warning);
                    histories.Add(groups.Select(group => new TimeMachineHistory(group, TimeMachineHistoryType.UserInput, false)).ToArray());
                }
            }

            if (visiblePages.Count > 1)
            {
                if (currentMode == 0)
                {
                    if (GridTransparencyFakeBackground.Background == Brushes.Transparent) BtnHideInkCanvas_Click(null, null);
                    SwitchBackground(null, null);
                }
                AppendUInkPages(visiblePages, histories, initialPage);
            }
            else
            {
                ImportUInkPage(histories[0], visiblePages[0].PrimaryCanvas?.Background);
            }

            if (document.Status != UInkReadStatus.Ok) warnings.Add("文件不完整，已尽力恢复可读内容");
            if (visiblePages.Any(page => document.GetWorkspace(page.WorkspaceGuid)?.WorkspaceType == UInkWorkspaceType.Presentation))
                warnings.Add("已显示 UInk 幻灯片墨迹，未绑定到 PowerPoint 放映");
            if (warnings.Count > 0) ShowNotification(string.Join("；", warnings));
            if (document.Warnings.Count > 0)
                LogHelper.WriteLogToFile("UInk 读取：" + string.Join("; ", document.Warnings), LogHelper.LogType.Warning);

            return true;
        }

        private void ImportUInkPage(TimeMachineHistory[] history, UInkBackground background)
        {
            var previousStrokes = new StrokeCollection(inkCanvas.Strokes);
            ClearStrokes(true);
            if (history.Length == 0)
            {
                if (previousStrokes.Count > 0) timeMachine.CommitStrokeEraseHistory(previousStrokes);
            }
            for (int i = 0; i < history.Length; i++)
            {
                ApplyHistoryToCanvas(history[i]);
                if (i == 0 && previousStrokes.Count > 0)
                    timeMachine.CommitStrokeShapeHistory(previousStrokes, history[i].CurrentStroke);
                else timeMachine.CommitStrokeUserInputHistory(history[i].CurrentStroke);
            }
            int pageIndex = GetCurrentFreezePageIndex();
            uinkPageBackgrounds[pageIndex] = background;
            ApplyUInkBackground(pageIndex);
            MarkCurrentPageInkChanged();
        }

        private void AppendUInkPages(List<UInkPage> pages, List<TimeMachineHistory[]> histories, int initialPage)
        {
            bool reuseBlankPage = WhiteboardTotalCount == 1 && !IsCurrentPageFrozen && inkCanvas.Strokes.Count == 0 &&
                inkCanvas.Children.Count == 0 && !timeMachine.CanUndo && !timeMachine.CanRedo &&
                uinkPageBackgrounds[1] == null && pageLastUserInkMutationUtc[1] == DateTime.MinValue;
            int start = reuseBlankPage ? 1 : WhiteboardTotalCount + 1;
            int total = checked(start + pages.Count - 1);
            EnsureWhiteboardPageCapacity(total);
            VideoPresenter_BeforePageLeave();
            PauseAllCanvasMediaPlayback();
            SaveStrokes();
            ClearStrokes(true);

            for (int i = 0; i < pages.Count; i++)
            {
                int destination = start + i;
                TimeMachineHistories[destination] = histories[i];
                savedMultiTouchModeStates[destination] = savedMultiTouchModeStates[CurrentWhiteboardIndex];
                uinkPageBackgrounds[destination] = pages[i].PrimaryCanvas?.Background;
                frozenPages[destination] = false;
                pageLastUserInkMutationUtc[destination] = DateTime.UtcNow;
            }
            WhiteboardTotalCount = total;
            CurrentWhiteboardIndex = start + initialPage;
            RestoreStrokes();
            VideoPresenter_OnPageChanged();
            UpdateIndexInfoDisplay();
            RefreshBlackBoardSidePageListView();
        }

        private void ApplyUInkBackground(int pageIndex)
        {
            inkCanvas.Background = UInkStrokeConverter.BackgroundBrush(uinkPageBackgrounds[pageIndex]);
        }
    }
}
