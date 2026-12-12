using System.Collections;
using System.Diagnostics;

namespace ANcpLua.Roslyn.Utilities.Testing.MSBuild;

/// <summary>
///     Runs a process to its end and collects its standard output and standard error line by line.
/// </summary>
/// <remarks>
///     Meziantou.Framework had this as <c>ProcessStartInfo.RunAsTaskAsync</c> up to 5.0.15 and removed it in 6.0;
///     the types here keep its names, so code that reads <see cref="BuildResult.Output" /> compiles as before.
/// </remarks>
public static class ProcessRunner
{
    /// <summary>
    ///     Starts the process, waits until it has exited and its output is read, and returns its exit code and output.
    /// </summary>
    /// <param name="startInfo">
    ///     The process to start. Standard output and standard error are redirected and shell execution is turned off.
    /// </param>
    /// <param name="cancellationToken">Kills the process and its descendants when cancelled.</param>
    /// <returns>The exit code and the output lines in the order they arrived.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled before the process exited.</exception>
    public static async Task<ProcessResult> RunAsync(ProcessStartInfo startInfo,
        CancellationToken cancellationToken = default)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.UseShellExecute = false;

        var lines = new List<ProcessOutput>();
        using var process = new Process();
        process.StartInfo = startInfo;
        process.OutputDataReceived += (_, e) => Add(lines, ProcessOutputType.StandardOutput, e.Data);
        process.ErrorDataReceived += (_, e) => Add(lines, ProcessOutputType.StandardError, e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            // Returns once the process has exited and both redirected streams reached their end.
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process exited in the meantime.
            }

            throw;
        }

        lock (lines)
            return new ProcessResult(process.ExitCode, new ProcessOutputCollection([.. lines]));
    }

    private static void Add(List<ProcessOutput> lines, ProcessOutputType type, string? text)
    {
        if (text is null)
            return;

        lock (lines)
            lines.Add(new ProcessOutput(type, text));
    }
}

/// <summary>
///     The exit code and output of a process that <see cref="ProcessRunner" /> ran.
/// </summary>
public sealed class ProcessResult
{
    internal ProcessResult(int exitCode, ProcessOutputCollection output)
    {
        ExitCode = exitCode;
        Output = output;
    }

    /// <summary>
    ///     Gets the process exit code.
    /// </summary>
    public int ExitCode { get; }

    /// <summary>
    ///     Gets the output lines of standard output and standard error, in the order they arrived.
    /// </summary>
    public ProcessOutputCollection Output { get; }
}

/// <summary>
///     The stream an output line came from.
/// </summary>
public enum ProcessOutputType
{
    /// <summary>
    ///     Standard output.
    /// </summary>
    StandardOutput = 0,

    /// <summary>
    ///     Standard error.
    /// </summary>
    StandardError = 1
}

/// <summary>
///     One line a process wrote.
/// </summary>
public sealed class ProcessOutput
{
    internal ProcessOutput(ProcessOutputType type, string text)
    {
        Type = type;
        Text = text;
    }

    /// <summary>
    ///     Gets the stream the line came from.
    /// </summary>
    public ProcessOutputType Type { get; }

    /// <summary>
    ///     Gets the text of the line, without its line break.
    /// </summary>
    public string Text { get; }

    /// <summary>
    ///     Deconstructs the line into its stream and text.
    /// </summary>
    /// <param name="type">The stream the line came from.</param>
    /// <param name="text">The text of the line.</param>
    public void Deconstruct(out ProcessOutputType type, out string text)
    {
        type = Type;
        text = Text;
    }

    /// <summary>
    ///     Returns the stream and the text, as in <c>StandardOutput: Build succeeded.</c>
    /// </summary>
    /// <returns>The stream and the text.</returns>
    public override string ToString()
    {
        return $"{Type}: {Text}";
    }
}

/// <summary>
///     The output lines of a process, in the order they arrived.
/// </summary>
public sealed class ProcessOutputCollection : IReadOnlyList<ProcessOutput>
{
    private readonly ProcessOutput[] _lines;

    internal ProcessOutputCollection(ProcessOutput[] lines)
    {
        _lines = lines;
    }

    /// <summary>
    ///     Gets the line at the specified index.
    /// </summary>
    /// <param name="index">The zero-based index of the line.</param>
    public ProcessOutput this[int index] => _lines[index];

    /// <summary>
    ///     Gets the number of lines.
    /// </summary>
    public int Count => _lines.Length;

    /// <summary>
    ///     Returns an enumerator over the lines.
    /// </summary>
    /// <returns>An enumerator over the lines.</returns>
    public IEnumerator<ProcessOutput> GetEnumerator()
    {
        return ((IEnumerable<ProcessOutput>)_lines).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    /// <summary>
    ///     Returns every line with its stream, one per line.
    /// </summary>
    /// <returns>The lines, joined with <see cref="Environment.NewLine" />.</returns>
    public override string ToString()
    {
        return string.Join(Environment.NewLine, _lines.Select(static line => line.ToString()));
    }
}
