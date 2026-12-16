using System.Printing;

namespace RoboaEditor.App;

/// <summary>프린터에 걸려 있는 인쇄 하나. Printed와 Pages는 스풀러가 아는 만큼이고, 모르면 0이다.</summary>
internal sealed record QueuedPrint(string Printer, int Id, string Name, string State, bool Problem, int Pages, int Printed, DateTime Submitted, string Owner)
{
    /// <summary>이미 취소를 받아 대기열에서 빠지는 중이면 true.</summary>
    public bool Cancelling { get; init; }

    public string Key => $"{Printer}\u001f{Id}\u001f{Name}\u001f{State}\u001f{Pages}\u001f{Printed}";
}

/// <summary>프린터 하나의 지금 상태와 걸려 있는 인쇄들. State가 null이면 찍을 준비가 되어 있다.</summary>
internal sealed record PrinterQueue(PrinterInfo Printer, string? State, bool Problem, IReadOnlyList<QueuedPrint> Prints)
{
    public string Key => $"{Printer.FullName}\u001f{State}\u001e{string.Join("\u001e", Prints.Select(p => p.Key))}";
}

/// <summary>
/// Windows 인쇄 대기열 읽기와 취소. 이 PC의 다른 프로그램이 보낸 인쇄도 함께 보인다.
/// 프린터 개체는 만든 스레드에서만 쓸 수 있으므로, 부를 때마다 새로 열어 값만 꺼내 준다. 백그라운드에서 부른다.
/// </summary>
internal static class PrintQueues
{
    private static readonly EnumeratedPrintQueueTypes[] Kinds =
        [EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections];

    /// <summary>
    /// 종이에 찍는 프린터는 걸린 인쇄가 없어도 꺼져 있는지 볼 수 있게 모두 담고, 파일로 저장하는 프린터는 걸린 인쇄가 있을 때만 담는다.
    /// 순서는 프린터 고르기 목록과 같다.
    /// </summary>
    public static IReadOnlyList<PrinterQueue> Load()
    {
        var found = new List<PrinterQueue>();
        try
        {
            var order = Printers.Load();
            var printers = order.ToDictionary(p => p.FullName);
            using var server = new LocalPrintServer();
            foreach (var queue in server.GetPrintQueues(Kinds))
            {
                using (queue)
                {
                    if (!printers.TryGetValue(queue.FullName, out var printer)) continue;
                    // 목록으로 받은 프린터 개체는 받을 때의 값만 들고 있어서, 다시 읽어야 지금 걸린 인쇄가 보인다.
                    queue.Refresh();
                    var prints = Read(queue);
                    if (printer.IsVirtual && prints.Count == 0) continue;
                    var (state, problem) = Describe(queue.QueueStatus);
                    found.Add(new PrinterQueue(printer, state, problem, prints));
                }
            }
            return order.Select(p => found.FirstOrDefault(q => q.Printer == p)).OfType<PrinterQueue>().ToList();
        }
        catch (Exception ex) when (Printers.IsPrintFailure(ex))
        {
        }
        return found;
    }

    private static List<QueuedPrint> Read(PrintQueue queue)
    {
        var prints = new List<QueuedPrint>();
        try
        {
            foreach (var job in queue.GetPrintJobInfoCollection())
            {
                using (job)
                {
                    var (state, problem) = Describe(job.JobStatus);
                    prints.Add(new QueuedPrint(queue.FullName, job.JobIdentifier, job.Name ?? "", state, problem,
                        job.NumberOfPages, job.NumberOfPagesPrinted, job.TimeJobSubmitted.ToLocalTime(), job.Submitter ?? "")
                    {
                        Cancelling = IsCancelling(job.JobStatus),
                    });
                }
            }
        }
        catch (Exception ex) when (Printers.IsPrintFailure(ex))
        {
            // 읽는 사이에 인쇄가 끝나 사라지면 그 프린터는 읽은 데까지만 보여 준다.
        }
        return prints.OrderBy(p => p.Submitted).ThenBy(p => p.Id).ToList();
    }

    /// <summary>걸려 있는 인쇄를 취소한다. 이미 끝났거나 취소할 권한이 없으면 false.</summary>
    public static bool Cancel(string printer, int id)
    {
        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueues(Kinds).FirstOrDefault(q => q.FullName == printer);
            if (queue is null) return false;
            queue.Refresh();
            using var job = queue.GetJob(id);
            job.Cancel();
            return true;
        }
        catch (Exception ex) when (Printers.IsPrintFailure(ex))
        {
            return false;
        }
    }

    /// <summary>인쇄 하나의 상태를 한마디로. 여러 상태가 겹치면 사람이 손써야 하는 것을 먼저 알린다.</summary>
    public static (string State, bool Problem) Describe(PrintJobStatus status)
    {
        if (IsCancelling(status)) return ("취소하는 중", false);
        if (status.HasFlag(PrintJobStatus.PaperOut)) return ("용지가 없어요", true);
        if (status.HasFlag(PrintJobStatus.Offline)) return ("프린터가 꺼져 있거나 연결이 끊겼어요", true);
        if (status.HasFlag(PrintJobStatus.UserIntervention)) return ("프린터에서 확인이 필요해요", true);
        if (status.HasFlag(PrintJobStatus.Error)) return ("오류가 났어요", true);
        if (status.HasFlag(PrintJobStatus.Blocked)) return ("앞의 인쇄에 막혀 있어요", true);
        if (status.HasFlag(PrintJobStatus.Paused)) return ("일시 중지", false);
        if (status.HasFlag(PrintJobStatus.Printed) || status.HasFlag(PrintJobStatus.Completed)) return ("인쇄 끝", false);
        if (status.HasFlag(PrintJobStatus.Printing)) return ("인쇄 중", false);
        if (status.HasFlag(PrintJobStatus.Spooling)) return ("프린터로 보내는 중", false);
        return ("대기 중", false);
    }

    private static bool IsCancelling(PrintJobStatus status) =>
        status.HasFlag(PrintJobStatus.Deleting) || status.HasFlag(PrintJobStatus.Deleted);

    /// <summary>프린터의 상태를 한마디로. 찍을 준비가 되어 있으면 State가 null이다.</summary>
    public static (string? State, bool Problem) Describe(PrintQueueStatus status)
    {
        if (status.HasFlag(PrintQueueStatus.Offline) || status.HasFlag(PrintQueueStatus.NotAvailable) || status.HasFlag(PrintQueueStatus.ServerUnknown))
            return ("꺼져 있거나 연결이 끊겼어요", true);
        if (status.HasFlag(PrintQueueStatus.PaperJam)) return ("용지가 걸렸어요", true);
        if (status.HasFlag(PrintQueueStatus.PaperOut)) return ("용지가 없어요", true);
        if (status.HasFlag(PrintQueueStatus.PaperProblem)) return ("용지를 확인해 주세요", true);
        if (status.HasFlag(PrintQueueStatus.NoToner)) return ("잉크나 토너가 없어요", true);
        if (status.HasFlag(PrintQueueStatus.DoorOpen)) return ("덮개가 열려 있어요", true);
        if (status.HasFlag(PrintQueueStatus.OutputBinFull)) return ("나온 종이를 치워 주세요", true);
        if (status.HasFlag(PrintQueueStatus.UserIntervention) || status.HasFlag(PrintQueueStatus.ManualFeed)) return ("프린터에서 확인이 필요해요", true);
        if (status.HasFlag(PrintQueueStatus.Error)) return ("오류가 났어요", true);
        if (status.HasFlag(PrintQueueStatus.Paused)) return ("일시 중지", false);
        if (status.HasFlag(PrintQueueStatus.TonerLow)) return ("잉크나 토너가 얼마 없어요", false);
        if (status.HasFlag(PrintQueueStatus.Printing) || status.HasFlag(PrintQueueStatus.Processing) || status.HasFlag(PrintQueueStatus.IOActive))
            return ("인쇄 중", false);
        if (status.HasFlag(PrintQueueStatus.WarmingUp) || status.HasFlag(PrintQueueStatus.Initializing)) return ("준비하는 중", false);
        return (null, false);
    }
}
