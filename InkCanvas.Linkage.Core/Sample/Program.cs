using System;
using InkCanvasLinkage.Core;

var options = new PresentationLinkOptions
{
    Log = (message, level) => Console.Error.WriteLine($"[{level}] {message}")
};

using var source = PresentationLinkSourceFactory.Create(PresentationLinkMode.Com, options);
source.StateChanged += state => Console.WriteLine(
    $"已连接: {state.IsConnected}，放映中: {state.IsInSlideShow}，页码: {state.CurrentSlide}/{state.TotalSlides}");

source.StartMonitoring();
Console.WriteLine("请在 PowerPoint 中开始放映并翻页，按 Enter 退出。");
Console.ReadLine();
