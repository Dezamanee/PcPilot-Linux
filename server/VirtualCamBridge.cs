namespace PcPilot.Server;

internal sealed class VirtualCamBridge
{
    public bool CameraOn => false;

    public string LastError => "Виртуальная камера OBS в Linux-версии не управляется сервером";

    public Task<bool> EnsureCameraAsync() => Task.FromResult(false);

    public Task StopCameraAsync() => Task.CompletedTask;
}
