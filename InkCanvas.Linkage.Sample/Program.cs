using InkCanvas.Linkage.Sample;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    switch (args)
    {
        case ["pptmon"]:
        case ["pptmon", _]:
            await PptmonAdapter.RunAsync(args.Length == 2 ? args[1] : "pptmon", stop.Token);
            break;
        case ["officejs"]:
            await OfficeJsAdapter.RunAsync(stop.Token);
            break;
        case ["--selfcheck"]:
            await SelfCheck.RunAsync();
            break;
        default:
            Console.WriteLine("InkCanvas.Linkage.Sample pptmon [pipeName] | officejs | --selfcheck");
            return args is [] or ["--help"] ? 0 : 1;
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
return 0;
