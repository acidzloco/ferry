using System.Runtime.InteropServices;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Hardware.Camera2;
using Android.Hardware.Camera2.Params;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Ferry.Mobile.Services;
using Java.Util.Concurrent;

namespace Ferry.Android.Platform;

/// <summary>The back camera (Camera2) for the pairing scanner. It hands out grey pictures from memory and writes nothing.</summary>
public sealed class QrCamera(Context context) : IQrCamera
{
    public bool Exists => context.PackageManager?.HasSystemFeature(PackageManager.FeatureCameraAny) == true;

    public Task<bool> AllowAsync() => MainActivity.EnsurePermissionAsync(global::Android.Manifest.Permission.Camera);

    public IDisposable Start(Action<CameraFrame> frame, Action<string> failed)
    {
        if (context.GetSystemService(Context.CameraService) is not CameraManager manager) throw new InvalidOperationException("no camera service");
        try { return new Running(manager, frame, failed); }
        catch (Java.Lang.Exception e) { throw new InvalidOperationException(e.Message ?? e.GetType().Name); }
    }

    /// <summary>One run of the camera, all of it on its own thread.</summary>
    private sealed class Running : IDisposable
    {
        private const int WantWidth = 1280;
        private const int WantHeight = 720;

        private readonly Lock _gate = new();
        private readonly Action<CameraFrame> _frame;
        private readonly Action<string> _failed;
        private readonly HandlerThread _thread;
        private readonly Handler _handler;
        private readonly ImageReader _reader;
        private readonly int _rotation;
        private readonly byte[] _grey;
        private CameraDevice? _device;
        private CameraCaptureSession? _session;
        private bool _stopped;
        /// <summary>Android still owes an answer to OpenCamera: the thread must live to take it, or the camera would stay open.</summary>
        private bool _opening = true;

        public Running(CameraManager manager, Action<CameraFrame> frame, Action<string> failed)
        {
            _frame = frame;
            _failed = failed;
            var id = Pick(manager);
            var about = manager.GetCameraCharacteristics(id);
            _rotation = ((about.Get(CameraCharacteristics.SensorOrientation!) as Java.Lang.Integer)?.IntValue() ?? 90) % 360;
            var size = PickSize(about);
            _grey = new byte[size.Width * size.Height];
            _thread = new HandlerThread("ferry-qr");
            _thread.Start();
            _handler = new Handler(_thread.Looper!);
            _reader = ImageReader.NewInstance(size.Width, size.Height, ImageFormatType.Yuv420888, 2);
            _reader.SetOnImageAvailableListener(new ImageListener(this), _handler);
            try { manager.OpenCamera(id, new DeviceEvents(this), _handler); }
            catch (Java.Lang.Exception)
            {
                _opening = false;
                Dispose();
                throw;
            }
        }

        private static string Pick(CameraManager manager)
        {
            var ids = manager.GetCameraIdList();
            foreach (var id in ids)
                if ((manager.GetCameraCharacteristics(id).Get(CameraCharacteristics.LensFacing!) as Java.Lang.Integer)?.IntValue() == (int)LensFacing.Back) return id;
            return ids.Length > 0 ? ids[0] : throw new InvalidOperationException("no camera found");
        }

        private static global::Android.Util.Size PickSize(CameraCharacteristics about)
        {
            var map = about.Get(CameraCharacteristics.ScalerStreamConfigurationMap!)?.JavaCast<StreamConfigurationMap>();
            var sizes = map?.GetOutputSizes((int)ImageFormatType.Yuv420888) ?? [];
            // Enough pixels for a dense code; more only slows the reading down.
            return sizes.OrderBy(s => Math.Abs((long)s.Width * s.Height - WantWidth * WantHeight)).ThenBy(s => Math.Abs(s.Width - WantWidth)).FirstOrDefault()
                ?? throw new InvalidOperationException("the camera offers no usable picture");
        }

        private void Opened(CameraDevice device)
        {
            lock (_gate)
            {
                Answered();
                if (_stopped) { device.Close(); return; }
                _device = device;
                Try(() => device.CreateCaptureSession(new SessionConfiguration((int)SessionType.Regular,
                    [new OutputConfiguration(_reader.Surface!)], new OnHandler(_handler), new SessionEvents(this))));
            }
        }

        /// <summary>Under the gate.</summary>
        private void Answered()
        {
            if (_opening && _stopped) _thread.QuitSafely();
            _opening = false;
        }

        private void Closed(CameraDevice device, string why)
        {
            lock (_gate) Answered();
            device.Close();
            Fail(why);
        }

        private void Configured(CameraCaptureSession session)
        {
            lock (_gate)
            {
                if (_stopped || _device == null) { session.Close(); return; }
                _session = session;
                Try(() =>
                {
                    var request = _device.CreateCaptureRequest(CameraTemplate.Preview)!;
                    request.AddTarget(_reader.Surface!);
                    request.Set(CaptureRequest.ControlAfMode!, Java.Lang.Integer.ValueOf((int)ControlAFMode.ContinuousPicture));
                    session.SetRepeatingRequest(request.Build()!, null, _handler);
                });
            }
        }

        private void Try(Action action)
        {
            try { action(); }
            catch (Java.Lang.Exception e) { Fail(e.Message ?? e.GetType().Name); }
        }

        private void Fail(string why)
        {
            if (!Volatile.Read(ref _stopped)) _failed(why);
        }

        private void Available(ImageReader reader)
        {
            if (Volatile.Read(ref _stopped)) return;
            try
            {
                using var image = reader.AcquireLatestImage();
                if (image?.GetPlanes() is not [var y, ..] || y.Buffer is not { } buffer) { image?.Close(); return; }
                var (width, height, stride) = (image.Width, image.Height, y.RowStride);
                var from = buffer.GetDirectBufferAddress();
                var fits = from != IntPtr.Zero && width * height <= _grey.Length && (long)stride * (height - 1) + width <= buffer.Capacity();
                if (fits)
                    for (var row = 0; row < height; row++) Marshal.Copy(from + row * stride, _grey, row * width, width);
                image.Close();
                if (fits) _frame(new CameraFrame(_grey, width, height, _rotation));
            }
            catch (Java.Lang.IllegalStateException) { } // closed meanwhile
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_stopped) return;
                Volatile.Write(ref _stopped, true);
                try { _session?.Close(); } catch (Java.Lang.Exception) { }
                try { _device?.Close(); } catch (Java.Lang.Exception) { }
                _session = null;
                _device = null;
                // After the picture that may be in use on the camera's thread.
                _handler.Post(() => _reader.Close());
                if (!_opening) _thread.QuitSafely();
            }
        }

        private sealed class DeviceEvents(Running owner) : CameraDevice.StateCallback
        {
            public override void OnOpened(CameraDevice camera) => owner.Opened(camera);

            public override void OnDisconnected(CameraDevice camera) => owner.Closed(camera, "another app is using it");

            public override void OnError(CameraDevice camera, CameraError error) => owner.Closed(camera,
                error is CameraError.CameraInUse or CameraError.MaxCamerasInUse ? "another app is using it"
                    : error == CameraError.CameraDisabled ? "it is switched off on this phone" : "the camera reported an error");
        }

        private sealed class SessionEvents(Running owner) : CameraCaptureSession.StateCallback
        {
            public override void OnConfigured(CameraCaptureSession session) => owner.Configured(session);
            public override void OnConfigureFailed(CameraCaptureSession session) => owner.Fail("the camera refused the picture size");
        }

        private sealed class ImageListener(Running owner) : Java.Lang.Object, ImageReader.IOnImageAvailableListener
        {
            public void OnImageAvailable(ImageReader? reader) { if (reader != null) owner.Available(reader); }
        }

        private sealed class OnHandler(Handler handler) : Java.Lang.Object, IExecutor
        {
            public void Execute(Java.Lang.IRunnable? command) { if (command != null) handler.Post(command); }
        }
    }
}
