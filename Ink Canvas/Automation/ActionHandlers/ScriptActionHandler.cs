using Ink_Canvas.Helpers;
using Ink_Canvas.Models;
using Ink_Canvas.WorkflowAutomation.Abstractions;
using Ink_Canvas.WorkflowAutomation.Actions;
using Ink_Canvas.WorkflowAutomation.Models;
using Ink_Canvas.WorkflowAutomation.Rules;
using Ink_Canvas.WorkflowAutomation.Services;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Interop;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Windows;
using ActionModel = Ink_Canvas.WorkflowAutomation.Models.Action;

namespace Ink_Canvas.WorkflowAutomation.ActionHandlers
{
    /// <summary>
    /// 「运行脚本」行动处理器：在 Jint 沙箱中执行用户 JavaScript。
    /// </summary>
    public class ScriptActionHandler
    {
        public ScriptActionHandler(IActionService actionService)
        {
            actionService.RegisterActionHandler(ScriptAction.ActionId, (settings, guid) =>
            {
                var s = settings as ScriptActionSettings;
                if (s == null || string.IsNullOrWhiteSpace(s.Script)) return;
                Run(s.Script);
            });
        }

        private static void Run(string script)
        {
            var engine = new Engine(options => options
                .TimeoutInterval(TimeSpan.FromSeconds(5))
                .MaxStatements(100000)
                .LimitRecursion(64)
                .LimitMemory(32 * 1024 * 1024));

            engine.SetValue("log", new ClrFunction(engine, "log", (_, args) =>
            {
                LogHelper.WriteLogToFile("[Script] " + ArgString(args, 0), LogHelper.LogType.Info);
                return JsValue.Undefined;
            }));

            engine.SetValue("notify", new ClrFunction(engine, "notify", (_, args) =>
            {
                var message = ArgString(args, 0);
                if (!string.IsNullOrEmpty(message))
                {
                    var typeText = ArgString(args, 1);
                    var type = Enum.TryParse<NotificationMessageType>(typeText, true, out var parsed)
                        ? parsed
                        : NotificationMessageType.Other;
                    Application.Current?.Dispatcher?.Invoke(() =>
                        ShowNotificationAction.ShowAutomationNotification(new ShowNotificationActionSettings
                        {
                            Message = message,
                            Type = type
                        }));
                }
                return JsValue.Undefined;
            }));

            engine.SetValue("invokeAction", new ClrFunction(engine, "invokeAction", (_, args) =>
            {
                var id = ArgString(args, 0);
                if (!AutomationRegistry.RegisteredActions.ContainsKey(id))
                    throw new ArgumentException($"Unknown action: {id}");
                var json = ArgString(args, 1);
                var set = new ActionSet { IsEnabled = true, IsRevertEnabled = false };
                set.Actions.Add(new ActionModel
                {
                    Id = id,
                    Settings = string.IsNullOrWhiteSpace(json) ? null : JToken.Parse(json)
                });
                AutomationBootstrap.Service.ActionService.Invoke(set);
                return JsValue.Undefined;
            }));

            engine.SetValue("runActionGroup", new ClrFunction(engine, "runActionGroup", (_, args) =>
            {
                var key = ArgString(args, 0);
                var service = AutomationBootstrap.Service;
                var group = service.ActionGroups.FirstOrDefault(g => g.Guid == key || g.Name == key);
                if (group == null) throw new ArgumentException($"Unknown action group: {key}");
                if (!AutomationGroupGuard.TryEnter(group.Guid))
                    throw new InvalidOperationException($"Action group is already running: {key}");
                try
                {
                    service.ActionService.Invoke(group);
                }
                finally
                {
                    AutomationGroupGuard.Exit(group.Guid);
                }
                return JsValue.Undefined;
            }));

            engine.SetValue("getState", new ClrFunction(engine, "getState", (_, args) =>
            {
                var state = Application.Current?.Dispatcher?.Invoke(() =>
                {
                    var mw = Application.Current?.MainWindow as MainWindow;
                    return new
                    {
                        annotationMode = mw?.inkCanvas?.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink,
                        floatingBarFolded = mw?.isFloatingBarFolded ?? false,
                        topmost = mw?.Topmost ?? false,
                        pptSlideshow = IsPPTSlideshowRule.Evaluate(null)
                    };
                });
                return JsValue.FromObject(engine, state);
            }));

            engine.Execute(script);
        }

        private static string ArgString(JsValue[] args, int index)
        {
            if (index >= args.Length) return "";
            var value = args[index];
            if (value == null || value.IsUndefined() || value.IsNull()) return "";
            return value.ToString();
        }
    }
}
