using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed partial class GpuLiquidGlassRenderer
{
    private readonly record struct AsyncFrameKey(PixelRegion Window, long SettingsRevision);
    private AsyncOpticalStage? _asyncOptical, _retiringAsync;
    private bool _asyncFailed;
    internal string AsyncDiagnostics => _asyncOptical?.Describe() ?? (_asyncFailed ? "disabled after failure" : "inactive");

    private void StopAsyncOptical()
    {
        if (_asyncOptical == null) return;
        _retiringAsync = _asyncOptical;
        _asyncOptical = null;
        _retiringAsync.Dispose();
        // The asynchronous stage has its own blur resources.
        _blurValid = _outputValid = _privateOpticalPending = false;
    }

    private bool TryRenderAsync(AsyncFrameKey key, DesktopSnapshot snapshot, PixelRegion crop, float blurPx,
        Vector4 inputUv, LiquidGlassParamsCB glass, out bool result)
    {
        result = false;
        if (_retiringAsync != null)
        {
            if (!_retiringAsync.CleanupComplete) return false;
            _retiringAsync = null;
        }
        if (_asyncFailed) return false;
        try
        {
            _asyncOptical ??= new AsyncOpticalStage(_dev11!, _vsBytecode!, _blurBytecode!, _glassBytecode!, _journal);
            var stage = _asyncOptical;
            if (stage.Failed || stage.BusyAgeMs >= 250)
                throw new InvalidOperationException(stage.Failed ? stage.Failure : "Asynchronous GPU stage stalled.");
            stage.Submit(key, snapshot, crop, blurPx, inputUv, glass);
            using var frame = stage.Take(key);
            if (frame == null)
            {
                // Initial switch retains the last complete sync frame. No UI wait.
                result = _presentedSurface != IntPtr.Zero;
                if (!result) { StopAsyncOptical(); return false; }
                return true;
            }

            var image = _d3dImage ??= new D3DImage();
            var timer = Stopwatch.StartNew();
            using var lease = PresentationLock.TryAcquire(image, 0);
            LastPresentationWaitMs = timer.Elapsed.TotalMilliseconds;
            if (!lease.Acquired)
            {
                PresentationDeferrals++; ConsecutivePresentationDeferrals++; RenderDeferred = true;
                frame.Return();
                result = _presentedSurface != IntPtr.Zero;
                return true;
            }
            ConsecutivePresentationDeferrals = 0;
            // The worker has observed a completed event query for this private
            // texture. Copy/flush and all D3DImage access remain on the UI.
            long start = Stopwatch.GetTimestamp();
            CopyToShared(frame.Texture);
            ReportSlowPresentation("async shared copy and flush", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (_presentedSurface != _sharedSurf9!.NativePointer)
            {
                image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _sharedSurf9.NativePointer, true);
                _presentedSurface = _sharedSurf9.NativePointer;
            }
            image.AddDirtyRect(new Int32Rect(0, 0, _outW, _outH));
            _presentedFrames++; LastPresentedSourceAt = frame.SourceAt;
            _lastSubmitMs = frame.SubmitMs;
            result = true;
            return true;
        }
        catch (Exception ex)
        {
            _journal.Write("ASYNC-OPTICAL", $"Trial suspended; using synchronous path: {ex.Message}");
            StopAsyncOptical(); _asyncFailed = true;
            return false;
        }
    }

    // One in-flight job + a replaceable latest-completed mailbox. A bounded
    // three-slot private texture pool permits recording, completed and UI-copy
    // ownership to overlap. No WPF or D3D9 resource is accessed on this worker.
    private sealed class AsyncOpticalStage : IDisposable
    {
        private readonly ID3D11Device _device;
        private readonly byte[] _vsCode, _blurCode, _glassCode;
        private readonly DiagnosticJournal _journal;
        private readonly CaptureWorker _worker;
        private readonly object _gate = new();
        private readonly List<Slot> _free = new(3);
        private readonly ResourceViewCache<ID3D11ShaderResourceView> _inputViews = new(4, 4_000_000);
        private readonly LatestFrameMailbox<Completed> _ready = new();
        private int _slots, _busy, _closed, _cleanupComplete;
        private long _started, _submitted, _completed, _superseded, _timeouts, _completionTicks;
        private string _failure = "";
        private ID3D11DeviceContext? _record, _immediate;
        private ID3D11VertexShader? _vs;
        private ID3D11PixelShader? _blur, _glass;
        private ID3D11SamplerState? _sampler;
        private ID3D11Buffer? _blurConstants, _glassConstants;
        private ID3D11Texture2D? _h, _v;
        private ID3D11RenderTargetView? _hTarget, _vTarget;
        private ID3D11ShaderResourceView? _hView, _vView;
        private int _blurW, _blurH;
        private DesktopSnapshot? _blurSnapshot, _lastRequested;
        private PixelRegion _blurCrop, _lastCrop;
        private float _blurRadius;
        private AsyncFrameKey _lastKey;
        private LiquidGlassParamsCB _lastGlass;
        private float _lastRadius;
        private bool _hasLast;
        internal AsyncOpticalStage(ID3D11Device device, byte[] vs, byte[] blur, byte[] glass, DiagnosticJournal journal)
        {
            _device = device.QueryInterface<ID3D11Device>();
            _vsCode = vs; _blurCode = blur; _glassCode = glass; _journal = journal;
            try { _worker = new CaptureWorker(); } catch { _device.Dispose(); throw; }
        }
        internal bool Failed => Volatile.Read(ref _failure).Length != 0;
        internal bool CleanupComplete => Volatile.Read(ref _cleanupComplete) != 0;
        internal string Failure => Volatile.Read(ref _failure);
        internal double BusyAgeMs => Volatile.Read(ref _busy) == 0 ? 0 :
            Math.Max(0, Environment.TickCount64 - Interlocked.Read(ref _started));
        internal string Describe() => $"submitted={Interlocked.Read(ref _submitted)}; completed={Interlocked.Read(ref _completed)}; superseded={Interlocked.Read(ref _superseded)}; GPU timeouts={Interlocked.Read(ref _timeouts)}; last submit-to-ready={Interlocked.Read(ref _completionTicks) / 1000.0:F2}ms; busy={BusyAgeMs:F1}ms";

        internal sealed class Slot : IDisposable
        {
            internal readonly int Width, Height;
            internal readonly ID3D11Texture2D Texture;
            internal readonly ID3D11RenderTargetView Target;
            internal readonly ID3D11Query Event;
            internal Slot(ID3D11Device device, int w, int h)
            {
                Width = w; Height = h;
                Texture = device.CreateTexture2D(Description(w, h));
                try
                {
                    Target = device.CreateRenderTargetView(Texture);
                    try { Event = device.CreateQuery(new QueryDescription(QueryType.Event, QueryFlags.None)); }
                    catch { Target.Dispose(); throw; }
                }
                catch { Texture.Dispose(); throw; }
            }
            public void Dispose() { Event.Dispose(); Target.Dispose(); Texture.Dispose(); }
        }
        internal sealed record Completed(AsyncFrameKey Key, long CreatedAt, long SourceAt, double SubmitMs, Slot Slot);
        internal sealed class Frame : IDisposable
        {
            private readonly AsyncOpticalStage _owner;
            private Completed? _value;
            internal Frame(AsyncOpticalStage owner, Completed value) { _owner = owner; _value = value; }
            internal ID3D11Texture2D Texture => _value!.Slot.Texture;
            internal long SourceAt => _value!.SourceAt;
            internal double SubmitMs => _value!.SubmitMs;
            private Completed DetachValue() => Interlocked.Exchange(ref _value, null)!;
            internal void Return() => _owner.ReturnReady(DetachValue());
            public void Dispose() { if (Interlocked.Exchange(ref _value, null) is { } value) _owner.ReturnSlot(value.Slot); }
        }
        private static Texture2DDescription Description(int w, int h) => new()
        {
            Width = (uint)w, Height = (uint)h, ArraySize = 1, MipLevels = 1,
            Format = Vortice.DXGI.Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
        };
        private Slot? RentSlot(int w, int h)
        {
            Slot? discard = null;
            lock (_gate)
            {
                if (_closed != 0) return null;
                int index = _free.FindIndex(x => x.Width == w && x.Height == h);
                if (index >= 0) { var slot = _free[index]; _free.RemoveAt(index); return slot; }
                if (_free.Count > 0) { discard = _free[0]; _free.RemoveAt(0); _slots--; }
                if (_slots >= 3) return null;
                _slots++;
            }
            discard?.Dispose();
            try { return new Slot(_device, w, h); }
            catch { lock (_gate) _slots--; throw; }
        }
        private void ReturnSlot(Slot slot)
        {
            lock (_gate)
            {
                if (_closed == 0) { _free.Add(slot); return; }
                _slots--;
            }
            slot.Dispose();
        }
        private void ReturnReady(Completed frame)
        {
            lock (_gate)
            {
                if (_closed != 0 || _readyPresent) { ReturnSlot(frame.Slot); return; }
                _ready.Publish(frame, old => ReturnSlot(old.Slot)); _readyPresent = true;
            }
        }
        private bool _readyPresent;
        internal Frame? Take(AsyncFrameKey key)
        {
            lock (_gate)
            {
                var ready = _ready.Take(); _readyPresent = false;
                if (ready == null) return null;
                if (ready.Key != key || Stopwatch.GetElapsedTime(ready.CreatedAt).TotalMilliseconds > 100)
                { ReturnSlot(ready.Slot); _hasLast = false; return null; }
                return new Frame(this, ready);
            }
        }

        internal void Submit(AsyncFrameKey key, DesktopSnapshot snapshot, PixelRegion crop, float blurPx,
            Vector4 inputUv, LiquidGlassParamsCB glass)
        {
            if (_closed != 0 || Failed || (_hasLast && ReferenceEquals(snapshot, _lastRequested) && crop == _lastCrop &&
                key == _lastKey && blurPx == _lastRadius && glass.Equals(_lastGlass))) return;
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
            Interlocked.Exchange(ref _started, Environment.TickCount64);
            var source = snapshot.AcquireGpuLease();
            if (source == null) { Volatile.Write(ref _busy, 0); return; }
            _lastRequested = snapshot; _lastCrop = crop; _lastKey = key; _lastRadius = blurPx; _lastGlass = glass; _hasLast = true;
            long created = Stopwatch.GetTimestamp();
            Interlocked.Increment(ref _submitted);
            _ = _worker.Submit(() =>
            {
                Slot? slot = null;
                try
                {
                    using (source)
                    {
                        if (Volatile.Read(ref _closed) != 0) return false;
                        Initialize();
                        int w = key.Window.Right - key.Window.Left, h = key.Window.Bottom - key.Window.Top;
                        slot = RentSlot(w, h);
                        if (slot == null) { Volatile.Write(ref _failure, "Private slot budget exhausted."); return false; }
                        var texture = source.Value;
                        var srv = _inputViews.Get(texture.NativePointer, (long)texture.Description.Width * texture.Description.Height,
                            () => _device.CreateShaderResourceView(texture));
                        long start = Stopwatch.GetTimestamp();
                        Draw(snapshot, crop, blurPx, inputUv, glass, srv, slot);
                        using var commands = _record!.FinishCommandList(false);
                        if (Volatile.Read(ref _closed) != 0) return false;
                        // Immediate context has ID3D11Multithread protection enabled
                        // by the renderer. The list executes as one state-restoring
                        // call, so capture copies and the UI cannot alter its state.
                        _immediate!.ExecuteCommandList(commands, true);
                        _immediate.End(slot.Event);
                        _immediate.Flush();
                        double submit = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        long wait = Stopwatch.GetTimestamp();
                        const AsyncGetDataFlags noFlush = (AsyncGetDataFlags)1;
                        while (Volatile.Read(ref _closed) == 0 &&
                            !(_immediate.GetData(slot.Event, noFlush, out int ready) && ready != 0))
                        {
                            if (Stopwatch.GetElapsedTime(wait).TotalMilliseconds >= 30)
                            {
                                Interlocked.Increment(ref _timeouts);
                                // Retire this slot instead of reusing an incomplete event.
                                lock (_gate) _slots--;
                                slot.Dispose(); slot = null;
                                Volatile.Write(ref _failure, "GPU completion query timed out.");
                                return false;
                            }
                            Thread.Sleep(1);
                        }
                        if (Volatile.Read(ref _closed) != 0) return false;
                        Interlocked.Exchange(ref _completionTicks, (long)(Stopwatch.GetElapsedTime(start).TotalMilliseconds * 1000));
                        lock (_gate)
                        {
                            if (_closed != 0) return false;
                            if (_ready.Publish(new Completed(key, created, snapshot.SourcePresentAt, submit, slot), old => ReturnSlot(old.Slot)))
                                Interlocked.Increment(ref _superseded);
                            _readyPresent = true; slot = null;
                            Interlocked.Increment(ref _completed);
                        }
                        return true;
                    }
                }
                catch (Exception ex) { Volatile.Write(ref _failure, ex.Message); return false; }
                finally
                {
                    if (slot != null) ReturnSlot(slot);
                    Volatile.Write(ref _busy, 0);
                }
            });
        }

        private void Initialize()
        {
            if (_record != null) return;
            _immediate = _device.ImmediateContext;
            _record = _device.CreateDeferredContext();
            _vs = _device.CreateVertexShader(_vsCode);
            _blur = _device.CreatePixelShader(_blurCode);
            _glass = _device.CreatePixelShader(_glassCode);
            _sampler = _device.CreateSamplerState(SamplerDescription.LinearClamp);
            _blurConstants = _device.CreateBuffer((uint)Marshal.SizeOf<BlurParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
            _glassConstants = _device.CreateBuffer((uint)Marshal.SizeOf<LiquidGlassParamsCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
        }
        private void EnsureBlur(int w, int h)
        {
            if (_h != null && _blurW == w && _blurH == h) return;
            ReleaseBlur(); _blurW = w; _blurH = h;
            _h = _device.CreateTexture2D(Description(w, h)); _hTarget = _device.CreateRenderTargetView(_h); _hView = _device.CreateShaderResourceView(_h);
            _v = _device.CreateTexture2D(Description(w, h)); _vTarget = _device.CreateRenderTargetView(_v); _vView = _device.CreateShaderResourceView(_v);
        }
        private void ReleaseBlur()
        {
            _hView?.Dispose(); _hTarget?.Dispose(); _h?.Dispose(); _h = null; _hView = null; _hTarget = null;
            _vView?.Dispose(); _vTarget?.Dispose(); _v?.Dispose(); _v = null; _vView = null; _vTarget = null;
            _blurSnapshot = null;
        }
        private void Draw(DesktopSnapshot snapshot, PixelRegion crop, float radius, Vector4 uv, LiquidGlassParamsCB glass,
            ID3D11ShaderResourceView source, Slot slot)
        {
            var ctx = _record!;
            int w = crop.Right - crop.Left, h = crop.Bottom - crop.Top;
            ctx.IASetInputLayout(null); ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.VSSetShader(_vs); ctx.PSSetSampler(0, _sampler);
            if (radius > .25f)
            {
                EnsureBlur(RenderingPolicy.BlurTargetSize(w, radius), RenderingPolicy.BlurTargetSize(h, radius));
                if (!ReferenceEquals(snapshot, _blurSnapshot) || crop != _blurCrop || radius != _blurRadius)
                {
                    BlurPass(_hTarget!, source, 1, 0, uv, new Vector2(.5f / w, .5f / h));
                    BlurPass(_vTarget!, _hView!, 0, 1, IdentityUv, new Vector2(.5f / _blurW, .5f / _blurH));
                    _blurSnapshot = snapshot; _blurCrop = crop; _blurRadius = radius;
                }
            }
            WriteConstants(ctx, _glassConstants!, glass);
            ctx.RSSetViewport(0, 0, slot.Width, slot.Height);
            ctx.OMSetRenderTargets(slot.Target); ctx.PSSetShader(_glass);
            ctx.PSSetConstantBuffer(0, _glassConstants);
            ctx.PSSetShaderResource(0, radius > .25f ? _vView! : source); ctx.Draw(3, 0);
            ctx.PSSetShaderResource(0, null!); ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);

            void BlurPass(ID3D11RenderTargetView target, ID3D11ShaderResourceView input, float x, float y, Vector4 map, Vector2 half)
            {
                WriteConstants(ctx, _blurConstants!, new BlurParamsCB { TexelSize = new Vector2(1f / w, 1f / h),
                    Direction = new Vector2(x, y), BlurRadiusPx = radius, InputUv = map, InputHalfTexel = half });
                ctx.RSSetViewport(0, 0, _blurW, _blurH); ctx.OMSetRenderTargets(target);
                ctx.PSSetShader(_blur); ctx.PSSetConstantBuffer(0, _blurConstants);
                ctx.PSSetShaderResource(0, input); ctx.Draw(3, 0); ctx.PSSetShaderResource(0, null!);
            }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            lock (_gate)
            {
                if (_ready.Take() is { } ready) _free.Add(ready.Slot);
                _readyPresent = false;
            }
            // Cleanup follows the outstanding job on its own thread; never join
            // the GPU worker from the launcher dispatcher.
            _ = _worker.Submit(() =>
            {
                try
                {
                    Slot[] free;
                    lock (_gate) { free = _free.ToArray(); _free.Clear(); _slots = 0; }
                    foreach (var slot in free) slot.Dispose();
                    _inputViews.Dispose(); ReleaseBlur(); _glassConstants?.Dispose(); _blurConstants?.Dispose(); _sampler?.Dispose();
                    _glass?.Dispose(); _blur?.Dispose(); _vs?.Dispose(); _record?.Dispose(); _immediate?.Dispose(); _device.Dispose();
                    return true;
                }
                finally { Volatile.Write(ref _cleanupComplete, 1); }
            });
            _worker.Dispose();
        }
    }
}
