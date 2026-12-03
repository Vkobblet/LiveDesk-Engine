using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiveDeskEngine.Library;
using Microsoft.Win32.SafeHandles;

namespace LiveDeskEngine.Engine;

internal static class NativeDesktopTrial
{
    internal static async Task Run(string host, string directory, string project, string primaryDisplay,
        Action started, CancellationToken token)
    {
        // A unique private local endpoint and kernel process check ensure that
        // assignment commands never go to an existing or impersonating host.
        string pipeName = "livedesk-native-trial-" + Guid.NewGuid().ToString("N");
        using var job = OpenKillOnCloseJob();
        var start = new ProcessStartInfo(host)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("serve");
        start.ArgumentList.Add("--socket");
        start.ArgumentList.Add(@"\\.\pipe\" + pipeName);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Native desktop host could not start.");
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        string phase = "Запуск нативного процесса";
        try
        {
            if (!AssignProcessToJobObject(job, process.SafeHandle)) throw new Win32Exception();
            _ = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            using var begin = CancellationTokenSource.CreateLinkedTokenSource(token);
            begin.CancelAfter(TimeSpan.FromSeconds(15));
            phase = "Подключение к нативному движку";
            await pipe.ConnectAsync(begin.Token);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid != (uint)process.Id)
                throw new InvalidDataException("Native desktop pipe server does not match the launched host.");
            var connection = new NativeDesktopProtocol(pipe);
            var hello = await connection.Send("hello", new { protocol = NativeDesktopProtocol.Version, client = "LiveDeskEngine" }, begin.Token);
            if (hello.ValueKind != JsonValueKind.Object || !hello.TryGetProperty("protocol", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int actual) ||
                actual != NativeDesktopProtocol.Version)
                throw new InvalidDataException("Native desktop host has an incompatible control protocol.");
            phase = "Поиск основного монитора";
            var outputs = await connection.Send("outputs", new { }, begin.Token);
            string output = NativeDesktopProtocol.FindOutput(outputs, primaryDisplay);
            phase = "Привязка нативной сцены к рабочему столу";
            await connection.Send("assign", new { output, project }, begin.Token);
            started();

            var wait = Task.Delay(TimeSpan.FromSeconds(30), token);
            if (await Task.WhenAny(wait, process.WaitForExitAsync()) != wait)
                throw new InvalidOperationException("Native desktop host exited during the trial.");
            await wait;
            phase = "Завершение пробы";
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await connection.Send("shutdown", new { }, shutdown.Token);
            await process.WaitForExitAsync(shutdown.Token);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"Нативная проба не ответила вовремя. Этап: {phase}.", error);
        }
        finally
        {
            // Kill-on-close also runs when the application terminates without
            // executing this block. Only this trial's process belongs to the job.
            job.Dispose();
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or TimeoutException) { }
        }
    }

    private static SafeFileHandle OpenKillOnCloseJob()
    {
        var job = CreateJobObject(0, null);
        if (!job.IsInvalid)
        {
            var limits = new JobExtendedLimits { Basic = new JobBasicLimits { Flags = 0x2000 } };
            if (SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobExtendedLimits>())) return job;
        }
        int error = Marshal.GetLastWin32Error();
        job.Dispose();
        throw new Win32Exception(error, "Could not create an automatically cleaned up native desktop trial.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobBasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobIoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobExtendedLimits
    {
        public JobBasicLimits Basic;
        public JobIoCounters Io;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref JobExtendedLimits limits, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
