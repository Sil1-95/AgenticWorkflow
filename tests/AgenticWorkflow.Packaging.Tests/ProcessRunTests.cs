using System.Diagnostics;
using System.Globalization;

namespace AgenticWorkflow.Packaging.Tests;

/// <summary>The runner every packaging test goes through must end, and say why, when a program leaves a process behind that keeps its output open.</summary>
public sealed class ProcessRunTests
{
    [Fact]
    public void A_process_left_holding_the_output_fails_the_run_with_evidence_instead_of_stalling_it()
    {
        var work = Directory.CreateTempSubdirectory("aw-run-").FullName;
        var holderId = Path.Combine(work, "holder.pid");

        try
        {
            // The script prints and exits at once; the ping it started shares its output and stays for minutes.
            var script = $"$holder = Start-Process ping.exe -ArgumentList '-n','300','127.0.0.1' -NoNewWindow -PassThru; Set-Content -LiteralPath '{holderId}' -Value $holder.Id; Write-Host 'script finished'";

            var failure = Assert.Throws<TimeoutException>(() => ReleaseFixture.Run("powershell.exe", ["-NoProfile", "-Command", script], runLimit: TimeSpan.FromMinutes(2), outputLimit: TimeSpan.FromSeconds(10)));

            Assert.Contains("exited with code 0, but its output was still open", failure.Message, StringComparison.Ordinal);
            Assert.Contains("script finished", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(holderId))
            {
                using var holder = Process.GetProcessById(int.Parse(File.ReadAllText(holderId).Trim(), CultureInfo.InvariantCulture));
                holder.Kill();
                holder.WaitForExit(TimeSpan.FromSeconds(30));
            }

            Directory.Delete(work, recursive: true);
        }
    }
}
