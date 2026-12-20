using Ink_Canvas.WorkflowAutomation.Models;
using System;

namespace Ink_Canvas.WorkflowAutomation.Models
{
    /// <summary>
    /// 标记设置属性使用多行文本编辑器。
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class MultilineAttribute : Attribute
    {
    }
}
