using OturumKalkani.Core.Models;

namespace OturumKalkani.Core.Camera;

/// <summary>Kamera çekim servisi soyutlaması (test edilebilirlik ve SOLID-I).</summary>
public interface ICameraCaptureService
{
    /// <summary>Fotoğrafı çeker, diske kaydeder ve dosya yolunu döndürür.</summary>
    Task<CaptureResult> CaptureAsync(CameraSettings camera, string outputDirectory, CancellationToken cancellationToken = default);

    /// <summary>Canlı önizleme döngüsü; iptal edilene kadar her karede <paramref name="onFrame"/> çağrılır.</summary>
    Task PreviewAsync(CameraSettings camera, Action<byte[]> onFrame, CancellationToken cancellationToken);
}
