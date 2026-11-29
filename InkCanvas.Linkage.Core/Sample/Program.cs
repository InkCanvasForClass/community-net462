using System;
using InkCanvasLinkage.Core;

const string usage = "用法: --com | --rot | --vsto | --help（默认 --com，VSTO 尚未完成）";
string flag = args.Length == 0 ? "--com" : args[0].ToLowerInvariant();
if (args.Length == 1 && flag == "--help")
{
    Console.WriteLine(usage);
    return 0;
}

PresentationLinkMode? mode = flag switch
{
    "--com" => PresentationLinkMode.Com,
    "--rot" => PresentationLinkMode.Rot,
    "--vsto" => PresentationLinkMode.Agent,
    _ => null
};
if (args.Length > 1 || !mode.HasValue)
{
    Console.Error.WriteLine(usage);
    return 2;
}

Console.WriteLine($"联动模式: {flag[2..].ToUpperInvariant()}");
if (mode == PresentationLinkMode.Agent)
    Console.Error.WriteLine("VSTO 联动尚未完成。此模式需要安装并启用 PPT Agent VSTO 加载项。");

var options = new PresentationLinkOptions
{
    Log = (message, level) => Console.Error.WriteLine($"[{level}] {message}")
};

using var source = PresentationLinkSourceFactory.Create(mode.Value, options);
source.StateChanged += state => Console.WriteLine(
    $"已连接: {state.IsConnected}，放映中: {state.IsInSlideShow}，页码: {state.CurrentSlide}/{state.TotalSlides}");

source.StartMonitoring();
Console.WriteLine("请在 PowerPoint 中开始放映并翻页，按 Enter 退出。");
Console.ReadLine();
return 0;
