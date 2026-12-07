using System.Text;

namespace OturumKalkani.Core.Logging;

/// <summary>
/// Bağımlılığı olmayan, dosya ve konsola yazan basit iş parçacığı güvenli günlükleyici.
/// Servis ve arayüz aynı dosyaya (%ProgramData%\OturumKalkani\Logs\oturumkalkani.log) yazabilir.
/// </summary>
public sealed class FileLogger : IDisposable
{
    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly long _maxBytes;
    private readonly bool _alsoConsole;
    private bool _disposed;

    public FileLogger(string filePath, long maxBytes = 2 * 1024 * 1024, bool alsoConsole = false)
    {
        _filePath = filePath;
        _maxBytes = maxBytes;
        _alsoConsole = alsoConsole;

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch
        {
            // Günlük klasörü açılamazsa yazma sırasında tekrar denenir.
        }
    }

    /// <summary>Aynı satırın art arda tekrarını engellemek için son yazılan imza.</summary>
    private string? _lastSignature;

    public void Info(string message) => Write("BILGI", message, null);

    public void Warn(string message) => Write("UYARI", message, null);

    public void Error(string message, Exception? exception = null) => Write("HATA", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var builder = new StringBuilder()
            .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
            .Append(" [").Append(level).Append("] ")
            .Append(message);

        if (exception is not null)
        {
            builder.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
        }

        var line = builder.ToString();

        if (_alsoConsole)
        {
            try
            {
                Console.WriteLine(line);
            }
            catch
            {
                // Konsol yoksa (servis) sessizce geç.
            }
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            // Arayüz ve servis aynı dosyaya yazdığı için birebir aynı satır iki kez düşmesin.
            var signature = level + "|" + message;
            if (_lastSignature == signature)
            {
                return;
            }

            _lastSignature = signature;

            try
            {
                RollIfNeeded();
                File.AppendAllText(_filePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Günlük yazımı uygulamayı asla düşürmemeli.
            }
        }
    }

    private void RollIfNeeded()
    {
        try
        {
            var info = new FileInfo(_filePath);
            if (!info.Exists || info.Length < _maxBytes)
            {
                return;
            }

            var old = Path.Combine(info.DirectoryName!, Path.GetFileNameWithoutExtension(_filePath) + ".1.log");
            File.Move(_filePath, old, overwrite: true);
        }
        catch
        {
            // Döndürme başarısızsa dosya büyümeye devam eder.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
