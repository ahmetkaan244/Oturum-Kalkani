using OturumKalkani.Core.Models;

namespace OturumKalkani.Service.Monitoring;

/// <summary>
/// Hatalı giriş sayacı. Hem <c>OturumKalkaniService</c> hem de birim testleri için ayrı tutulmuştur.
/// <para>
/// Kural: her 4625 sayacı 1 artırır; başarılı giriş (4624) sayacı sıfırlar. Sayaç eşiğe ulaştığında
/// <see cref="ThresholdReached"/> olayı tetiklenir ve sayaç sıfırlanır (eşik aşıldığında her
/// denemede yeni fotoğraf çekilmesin diye tekrar sayım başlar).
/// </para>
/// </summary>
public sealed class FailedLoginCounter
{
    private readonly object _gate = new();
    private int _count;

    /// <summary>Eşiğe ulaşıldığında tetiklenir; argüman olay bağlamıdır.</summary>
    public event EventHandler<LoginFailureContext>? ThresholdReached;

    /// <summary>Mevcut sayaç değeri.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    /// <summary>Hatalı girişi kaydeder ve gerekiyorsa eşik olayını tetikler.</summary>
    public void RegisterFailure(LoginFailureContext context, int threshold)
    {
        ArgumentNullException.ThrowIfNull(context);
        threshold = Math.Max(1, threshold);

        int newCount;
        lock (_gate)
        {
            _count++;
            newCount = _count;

            if (newCount >= threshold)
            {
                _count = 0;
            }
        }

        if (newCount >= threshold)
        {
            var enriched = context with { AttemptCount = newCount };
            ThresholdReached?.Invoke(this, enriched);
        }
    }

    /// <summary>Başarılı giriş sonrası sayacı sıfırlar.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _count = 0;
        }
    }
}
