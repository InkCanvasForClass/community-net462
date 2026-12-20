using Ink_Canvas.WorkflowAutomation.Models;

namespace Ink_Canvas.WorkflowAutomation.Actions
{
    /// <summary>
    /// 「运行脚本」行动的设置
    /// </summary>
    public class ScriptActionSettings
    {
        /// <summary>
        /// Jint JavaScript 脚本内容
        /// </summary>
        [Multiline]
        public string Script { get; set; } = "";
    }

    /// <summary>
    /// 执行一段 Jint JavaScript 脚本的行动。
    /// </summary>
    public static class ScriptAction
    {
        public const string ActionId = "inkcanvas.runscript";
    }
}
