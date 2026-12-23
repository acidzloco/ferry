using System.Runtime.InteropServices;
using AVFoundation;
using CoreFoundation;
using CoreMedia;
using CoreVideo;
using Ferry.Mobile.Services;

namespace Ferry.iOS.Platform;

/// <summary>The back camera for the pairing scanner. It hands out grey pictures from memory and writes nothing.</summary>
public sealed class AppleCamera : IQrCamera
{
    private static AVCaptureDevice? Device() => AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Video);

    public bool Exists => Device() != null;

    public Task<bool> AllowAsync() => AVCaptureDevice.RequestAccessForMediaTypeAsync(AVMediaTypes.Video.GetConstant()!);

    public IDisposable Start(Action<CameraFrame> frame, Action<string> failed) =>
        new Running(Device() ?? throw new InvalidOperationException("no camera"), frame);

    private sealed class Running : AVCaptureVideoDataOutputSampleBufferDelegate
    {
        private readonly AVCaptureSession _session = new() { SessionPreset = AVCaptureSession.Preset1280x720 };
        private readonly DispatchQueue _queue = new("ferry-qr");
        private readonly Action<CameraFrame> _frame;
        private byte[] _grey = [];
        private bool _stopped;

        public Running(AVCaptureDevice device, Action<CameraFrame> frame)
        {
            _frame = frame;
            var input = AVCaptureDeviceInput.FromDevice(device, out var error);
            if (input == null || error != null) throw new InvalidOperationException(error?.LocalizedDescription ?? "the camera is busy");
            var output = new AVCaptureVideoDataOutput
            {
                AlwaysDiscardsLateVideoFrames = true,
                WeakVideoSettings = new CVPixelBufferAttributes { PixelFormatType = CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange }.Dictionary,
            };
            if (!_session.CanAddInput(input) || !_session.CanAddOutput(output)) throw new InvalidOperationException("the camera is busy");
            _session.AddInput(input);
            _session.AddOutput(output);
            output.SetSampleBufferDelegate(this, _queue);
            _queue.DispatchAsync(_session.StartRunning); // blocks while the camera starts
        }

        public override void DidOutputSampleBuffer(AVCaptureOutput captureOutput, CMSampleBuffer sampleBuffer, AVCaptureConnection connection)
        {
            // iOS has few of these buffers: each must go back at once or the camera stops.
            using (sampleBuffer)
            {
                if (_stopped) return;
                using var pixels = sampleBuffer.GetImageBuffer() as CVPixelBuffer;
                if (pixels == null || pixels.Lock(CVPixelBufferLock.ReadOnly) != CVReturn.Success) return;
                int w = (int)pixels.Width, h = (int)pixels.Height;
                try
                {
                    if (_grey.Length != w * h) _grey = new byte[w * h];
                    var stride = (int)pixels.GetBytesPerRowOfPlane(0);
                    for (var y = 0; y < h; y++) Marshal.Copy(pixels.GetBaseAddress(0) + y * stride, _grey, y * w, w);
                }
                finally { pixels.Unlock(CVPixelBufferLock.ReadOnly); }
                _frame(new CameraFrame(_grey, w, h, 90)); // the sensor lies on its side while the phone is upright
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_stopped)
            {
                _stopped = true;
                _queue.DispatchAsync(_session.StopRunning);
            }
            base.Dispose(disposing);
        }
    }
}
