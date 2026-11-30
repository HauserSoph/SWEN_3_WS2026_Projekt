using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Paperless.OcrWorker;

public sealed class PdfTextRecognizer
{
    private readonly Func<string, string[], CancellationToken, Task<string>> run;

    public PdfTextRecognizer() : this(RunAsync)
    {
    }

    internal PdfTextRecognizer(Func<string, string[], CancellationToken, Task<string>> run)
    {
        this.run = run;
    }

    public async Task<string> RecognizeAsync(string pdfPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string input = Path.GetFullPath(pdfPath);
        DirectoryInfo pages = Directory.CreateTempSubdirectory("paperless-ocr-");
        try
        {
            string prefix = Path.Combine(pages.FullName, "page");
            await run("pdftoppm", ["-r", "300", "-gray", "-png", input, prefix], ct);

            FileInfo[] images = pages.GetFiles("page-*.png")
                .OrderBy(page => int.Parse(Path.GetFileNameWithoutExtension(page.Name).AsSpan(5), CultureInfo.InvariantCulture))
                .ToArray();
            if (images.Length == 0)
            {
                throw new OcrException("PDF rendering produced no pages.");
            }

            List<string> text = new(images.Length);
            foreach (FileInfo page in images)
            {
                string recognized = await run("tesseract", [page.FullName, "stdout", "-l", "deu+eng"], ct);
                text.Add(recognized.Trim());
            }
            return string.Join("\n\n", text);
        }
        finally
        {
            pages.Delete(recursive: true);
        }
    }

    private static async Task<string> RunAsync(string executable, string[] arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using Process process = new()
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        foreach (string argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            throw new OcrException($"Could not start {executable}.", exception);
        }

        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process exited between cancellation and termination.
            }
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(output, error);
            throw;
        }

        string diagnostics = await error;
        string result = await output;
        if (process.ExitCode != 0)
        {
            throw new OcrException($"{executable} exited with code {process.ExitCode}: {diagnostics.Trim()}");
        }
        return result;
    }
}
