using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace AvatarTransmute
{
    /// <summary>One parsed iFacialMocap packet.</summary>
    internal sealed class IFacialMocapFrame
    {
        private readonly Dictionary<string, float> blendShapes;

        internal IFacialMocapFrame(Dictionary<string, float> blendShapes)
        {
            this.blendShapes = blendShapes ?? new Dictionary<string, float>(StringComparer.Ordinal);
        }

        /// <summary>ARKit-style names mapped to 0..1 (the protocol sends 0..100).</summary>
        internal IReadOnlyDictionary<string, float> BlendShapes => blendShapes;

        /// <summary>Head Euler angles in degrees, as sent by the device (X, Y, Z).</summary>
        internal Vector3 HeadEulerAngles { get; private set; }
        internal Vector3 HeadPosition { get; private set; }
        internal Vector3 RightEyeEulerAngles { get; private set; }
        internal Vector3 LeftEyeEulerAngles { get; private set; }
        internal bool HasHead { get; private set; }
        internal bool HasRightEye { get; private set; }
        internal bool HasLeftEye { get; private set; }

        internal bool TryGetBlendShape(string name, out float value)
        {
            value = 0f;
            return !string.IsNullOrEmpty(name) && blendShapes.TryGetValue(name, out value);
        }

        internal void SetHead(Vector3 eulerAngles, Vector3 position)
        {
            HeadEulerAngles = eulerAngles;
            HeadPosition = position;
            HasHead = true;
        }

        internal void SetRightEye(Vector3 eulerAngles)
        {
            RightEyeEulerAngles = eulerAngles;
            HasRightEye = true;
        }

        internal void SetLeftEye(Vector3 eulerAngles)
        {
            LeftEyeEulerAngles = eulerAngles;
            HasLeftEye = true;
        }
    }

    /// <summary>
    /// UDP receiver and packet parser for iFacialMocap.
    /// Protocol: https://www.ifacialmocap.com/for-developer/ (accessed 2026-12-05).
    /// The PC sends the start command to the device's port 49983; the device then streams
    /// text frames to the PC's port 49983. Each frame is
    /// "Name-Value|...|=head#eulerX,eulerY,eulerZ,posX,posY,posZ|rightEye#x,y,z|leftEye#x,y,z|".
    /// Version 1.1.8+ replaces the blend-shape "-" separator with "&amp;" when the start command
    /// includes "|sendDataVersion=v2"; both forms are accepted below. v1 parameters are 0..100
    /// (normalised to 0..1). v2 exists because Facemotion3d-capable devices can send negative
    /// values and values above 100, so signed values are kept (divided by 100, not clamped).
    /// The official page does not define the position unit, so positions are passed through
    /// unchanged and treated as device values (not converted to metres).
    /// <para>
    /// The editor uses the single <see cref="Shared"/> receiver. This type is for the Unity
    /// editor main thread only: <see cref="CaptureMainThread"/> is invoked by
    /// <c>InitializeOnLoad</c> and every lifecycle entry point verifies the calling thread.
    /// Tests may construct isolated instances on free ports.
    /// </para>
    /// <para>
    /// Every <see cref="Start"/> and <see cref="Stop"/> advances a connection generation. The
    /// receive worker carries the generation it was started with, and frame publication, error
    /// publication and cleanup run only while that generation is still current inside the lock.
    /// A worker that outlived the join timeout therefore cannot overwrite a replacement
    /// connection's <see cref="Latest"/> frame or publish a stale error; it ends without touching
    /// the receiver. That is why the next <see cref="Start"/> may proceed even when the join
    /// times out.
    /// </para>
    /// <para>
    /// The socket is bound exclusively: <c>ReuseAddress</c> is disabled and Windows uses
    /// <c>ExclusiveAddressUse</c>. If another receiver, editor or application already owns the
    /// port, <see cref="Start"/> publishes an error and receives nothing instead of silently
    /// splitting datagrams between two sockets.
    /// </para>
    /// </summary>
    internal sealed class IFacialMocapReceiver : IDisposable
    {
        internal const int Port = 49983;
        internal const string StartCommand = "iFacialMocap_sahuasouryya9218sauhuiayeta91555dy3719";

        private static readonly object ActiveGate = new object();
        private static readonly List<IFacialMocapReceiver> ActiveReceivers = new List<IFacialMocapReceiver>();
        private static IFacialMocapReceiver shared;
        private static int mainThreadId;

        /// <summary>Injectable receive step; production uses UdpClient.Receive.</summary>
        internal delegate byte[] UdpReceive(UdpClient udp, IPEndPoint remote);

        // Guards the worker's view of the receiver (generation, running, client, latest, error)
        // against the main-thread lifecycle calls. Lock order is always gate -> ActiveGate.
        private readonly object gate = new object();
        private readonly int port;
        private readonly UdpReceive receive;
        private volatile bool running;
        private volatile string lastError;
        private UdpClient client;
        private Thread receiveThread;
        private int generation;
        private int completedReceiveLoops;
        private int lastCompletedGeneration = -1;
        private IFacialMocapFrame latest;
        private bool disposed;
        private bool activeRegistered;

        internal IFacialMocapReceiver(UdpReceive receive = null) : this(Port, receive)
        {
        }

        internal IFacialMocapReceiver(int port, UdpReceive receive = null)
        {
            RequireMainThread();
            this.port = port;
            this.receive = receive ?? DefaultReceive;
        }

        /// <summary>The editor-wide receiver; production code must use this instance.</summary>
        internal static IFacialMocapReceiver Shared
        {
            get
            {
                RequireMainThread();
                if (shared == null || shared.disposed)
                    shared = new IFacialMocapReceiver(Port, null);
                return shared;
            }
        }

        internal static int ActiveReceiverCount
        {
            get { lock (ActiveGate) return ActiveReceivers.Count; }
        }

        /// <summary>Workers of this receiver that have finished; used to synchronise tests.</summary>
        internal int CompletedReceiveLoopCount => Volatile.Read(ref completedReceiveLoops);

        /// <summary>Generation of the last worker of this receiver that finished.</summary>
        internal int LastCompletedGeneration => Volatile.Read(ref lastCompletedGeneration);

        private static byte[] DefaultReceive(UdpClient udp, IPEndPoint remote) => udp.Receive(ref remote);

        internal bool IsRunning => running;
        internal string LastError => lastError;
        internal int Generation { get { lock (gate) return generation; } }

        internal IFacialMocapFrame Latest
        {
            get
            {
                lock (gate) return latest;
            }
        }

        /// <summary>
        /// Binds the UDP port exclusively. When <paramref name="deviceAddress"/> is supplied, the
        /// official start command is sent to that device first. Receive-only operation is allowed
        /// when the device is already configured to send to this PC. Returns false and publishes
        /// <see cref="LastError"/> when the port is already in use or the socket cannot start.
        /// </summary>
        internal bool Start(string deviceAddress = null)
        {
            RequireMainThread();
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(IFacialMocapReceiver));
                if (running) return true;

                // Invalidate a worker left behind by a previous Stop whose join timed out. The
                // old worker checks this generation before every publication or cleanup.
                int workerGeneration = ++generation;

                UdpClient udp = null;
                try
                {
                    udp = new UdpClient();
                    try
                    {
                        // Never share the port: a second receiver would silently steal every
                        // other datagram and both would look "connected".
                        udp.Client.SetSocketOption(SocketOptionLevel.Socket,
                            SocketOptionName.ReuseAddress, false);
                        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                            udp.Client.ExclusiveAddressUse = true;
                        udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                        udp.Client.ReceiveTimeout = 100;
                    }
                    catch (Exception)
                    {
                        try { udp.Close(); }
                        catch (Exception) { }
                        throw;
                    }

                    client = udp;
                    running = true;
                    lastError = null;
                    RegisterActive();

                    if (!string.IsNullOrWhiteSpace(deviceAddress))
                        SendStartCommand(udp, deviceAddress.Trim());

                    var thread = new Thread(() => ReceiveLoop(workerGeneration, udp))
                    {
                        IsBackground = true,
                        Name = "Avatar Transmute iFacialMocap"
                    };
                    receiveThread = thread;
                    thread.Start();
                    return true;
                }
                catch (Exception error)
                {
                    // A failed Start must leave no binding, no published registration and no
                    // thread reference behind, even when the failure was a bind or send error.
                    running = false;
                    if (ReferenceEquals(client, udp)) client = null;
                    receiveThread = null;
                    UnregisterActive();
                    try { udp?.Close(); }
                    catch (Exception) { }
                    lastError = DescribeStartError(error);
                    return false;
                }
            }
        }

        private string DescribeStartError(Exception error)
        {
            string message = "The iFacialMocap receiver could not start: " + error.Message;
            var socket = error as SocketException;
            if (socket != null && socket.SocketErrorCode == SocketError.AddressAlreadyInUse)
                message += " UDP port " + port + " is already in use. Close the other application " +
                    "(for example iFacialMocap or another Unity editor) and try again.";
            return message;
        }

        /// <summary>
        /// Stops this receiver's worker. The generation is advanced first, so a worker that is
        /// still running (for example one blocked in a receive call beyond the join timeout)
        /// cannot publish a frame, publish an error or unregister a replacement connection. The
        /// socket is closed before the join. A join timeout is not reported as a completed stop:
        /// the stale worker ends on its own, and the next <see cref="Start"/> may proceed at once
        /// because the generation check makes it harmless.
        /// </summary>
        internal void Stop()
        {
            RequireMainThread();
            UdpClient udp;
            Thread thread;
            lock (gate)
            {
                generation++;
                running = false;
                udp = client;
                client = null;
                thread = receiveThread;
                receiveThread = null;
                UnregisterActive();
            }

            try { udp?.Close(); }
            catch (Exception) { }

            // Join outside the lock: the worker's failure path takes it. Closing the socket
            // normally makes a blocked Receive return at once, so this only waits for the
            // worker's final bookkeeping.
            if (thread != null && !ReferenceEquals(thread, Thread.CurrentThread) && thread.IsAlive)
            {
                try { thread.Join(300); }
                catch (Exception) { }
            }
        }

        private void RegisterActive()
        {
            lock (ActiveGate)
            {
                if (activeRegistered) return;
                ActiveReceivers.Add(this);
                activeRegistered = true;
            }
        }

        /// <summary>Removes this receiver's own registration, never a replacement's.</summary>
        private void UnregisterActive()
        {
            lock (ActiveGate)
            {
                if (!activeRegistered) return;
                ActiveReceivers.Remove(this);
                activeRegistered = false;
            }
        }

        private static void SendStartCommand(UdpClient udp, string deviceAddress)
        {
            IPAddress address;
            if (!IPAddress.TryParse(deviceAddress, out address))
            {
                var addresses = Dns.GetHostAddresses(deviceAddress);
                address = addresses.FirstOrDefault(value => value.AddressFamily == AddressFamily.InterNetwork)
                    ?? addresses.FirstOrDefault();
            }
            if (address == null) throw new InvalidOperationException("The iFacialMocap device address was not found.");
            var payload = Encoding.UTF8.GetBytes(StartCommand);
            udp.Send(payload, payload.Length, new IPEndPoint(address, Port));
        }

        private void ReceiveLoop(int workerGeneration, UdpClient udp)
        {
            try
            {
                var remote = new IPEndPoint(IPAddress.Any, 0);
                while (true)
                {
                    if (IsStale(workerGeneration)) return;
                    try
                    {
                        var data = receive(udp, remote);
                        if (data == null) continue;
                        var frame = Parse(Encoding.UTF8.GetString(data));
                        if (frame == null) continue;

                        // Publishing under the same lock as Start/Stop keeps a stale worker
                        // from overwriting the replacement connection's Latest frame, even when
                        // the stale receive returned a valid frame (audit P2D #2).
                        lock (gate)
                        {
                            if (workerGeneration != generation || !running) return;
                            latest = frame;
                        }
                    }
                    catch (SocketException error)
                    {
                        if (IsStale(workerGeneration)) return;
                        if (error.SocketErrorCode == SocketError.TimedOut ||
                            error.SocketErrorCode == SocketError.WouldBlock)
                            continue;
                        // A permanent socket failure ends this worker and publishes the reason;
                        // retrying forever on the same client never recovers and hides the
                        // error from the UI.
                        FailReceiveLoop(workerGeneration, error.Message, udp);
                        return;
                    }
                    catch (ObjectDisposedException error)
                    {
                        if (IsStale(workerGeneration)) return;
                        FailReceiveLoop(workerGeneration, error.Message, udp);
                        return;
                    }
                    catch (Exception error)
                    {
                        if (IsStale(workerGeneration)) return;
                        FailReceiveLoop(workerGeneration, error.Message, udp);
                        return;
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref lastCompletedGeneration, workerGeneration);
                Interlocked.Increment(ref completedReceiveLoops);
            }
        }

        private bool IsStale(int workerGeneration)
        {
            lock (gate) return workerGeneration != generation || !running;
        }

        /// <summary>
        /// Stops after an unrecoverable receive error and publishes the reason, but only while
        /// this worker's generation is still current. Stop or a later Start advances the
        /// generation, so a stale worker leaves the replacement connection untouched.
        /// </summary>
        private void FailReceiveLoop(int workerGeneration, string message, UdpClient failed)
        {
            lock (gate)
            {
                if (workerGeneration != generation || !running) return;
                lastError = message;
                running = false;
                if (ReferenceEquals(client, failed)) client = null;
                receiveThread = null;
                UnregisterActive();
                try { failed.Close(); }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// Parses one frame. Returns null when the packet has no usable blend-shape or pose data,
        /// so corrupted datagrams never replace the last valid frame.
        /// </summary>
        internal static IFacialMocapFrame Parse(string packet)
        {
            if (string.IsNullOrWhiteSpace(packet)) return null;
            packet = packet.Trim().TrimEnd('\0');
            int separator = packet.IndexOf('=');
            if (separator < 0) return null;

            var blendShapes = new Dictionary<string, float>(StringComparer.Ordinal);
            bool sawBlendShape = false;
            foreach (var token in packet.Substring(0, separator).Split('|'))
            {
                var item = token.Trim();
                if (item.Length == 0) continue;
                int delimiter = item.IndexOf('&');
                bool v2 = delimiter >= 0;
                if (!v2) delimiter = item.IndexOf('-');
                if (delimiter <= 0 || delimiter >= item.Length - 1) continue;
                string name = item.Substring(0, delimiter).Trim();
                if (name.Length == 0) continue;
                if (!TryParseNumber(item.Substring(delimiter + 1).Trim(), out float value)) continue;
                float normalized = value / 100f;
                if (!v2)
                {
                    // v1: the official page gives 0~100 for the "-" format, normalised to 0..1.
                    if (normalized < 0f) normalized = 0f;
                    if (normalized > 1f) normalized = 1f;
                }
                // v2 ("&", ios 1.1.8+ / Facemotion3d-compatible): parameters may be negative or
                // exceed 100. The "&" delimiter exists so a negative sign cannot collide with it,
                // so keep the signed value (e.g. -12 -> -0.12) instead of clamping it to zero.
                blendShapes[name] = normalized;
                sawBlendShape = true;
            }

            var frame = new IFacialMocapFrame(blendShapes);
            bool sawPose = false;
            foreach (var token in packet.Substring(separator + 1).Split('|'))
            {
                var item = token.Trim();
                if (item.Length == 0) continue;
                int hash = item.IndexOf('#');
                if (hash <= 0) continue;
                string name = item.Substring(0, hash);
                if (!TryParseVector(item.Substring(hash + 1), out var values)) continue;
                if (name == "head" && values.Length >= 6)
                {
                    frame.SetHead(new Vector3(values[0], values[1], values[2]),
                        new Vector3(values[3], values[4], values[5]));
                    sawPose = true;
                }
                else if (name == "rightEye" && values.Length >= 3)
                {
                    frame.SetRightEye(new Vector3(values[0], values[1], values[2]));
                    sawPose = true;
                }
                else if (name == "leftEye" && values.Length >= 3)
                {
                    frame.SetLeftEye(new Vector3(values[0], values[1], values[2]));
                    sawPose = true;
                }
            }
            return sawBlendShape || sawPose ? frame : null;
        }

        private static bool TryParseVector(string text, out float[] values)
        {
            var parts = text.Split(',');
            values = new float[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!TryParseNumber(parts[i].Trim(), out values[i])) return false;
            return parts.Length > 0;
        }

        private static bool TryParseNumber(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !float.IsNaN(value) && !float.IsInfinity(value);

        public void Dispose()
        {
            RequireMainThread();
            bool alreadyDisposed;
            lock (gate)
            {
                alreadyDisposed = disposed;
                disposed = true;
            }
            if (!alreadyDisposed) Stop();
        }

        /// <summary>Records the editor main thread; also called by test setup.</summary>
        internal static void CaptureMainThread()
        {
            mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        private static void RequireMainThread()
        {
            int expected = mainThreadId;
            if (expected == 0)
            {
                // InitializeOnLoad has not run in this host yet. Pin the first caller so the
                // type still refuses every other thread for the rest of the process.
                expected = Thread.CurrentThread.ManagedThreadId;
                mainThreadId = expected;
            }
            if (Thread.CurrentThread.ManagedThreadId != expected)
                throw new InvalidOperationException(
                    "IFacialMocapReceiver may only be used from the Unity editor main thread.");
        }

        [InitializeOnLoadMethod]
        private static void RegisterReloadCleanup()
        {
            CaptureMainThread();
            AssemblyReloadEvents.beforeAssemblyReload -= StopAll;
            AssemblyReloadEvents.beforeAssemblyReload += StopAll;
            EditorApplication.quitting -= StopAll;
            EditorApplication.quitting += StopAll;
        }

        /// <summary>
        /// Stops every active receiver (the shared one plus isolated test instances). This runs
        /// on the editor main thread only, so no Start can interleave: the former concurrent
        /// Stop/StopAll search race (audit P2D #1) is outside the supported contract.
        /// </summary>
        internal static void StopAll()
        {
            RequireMainThread();
            IFacialMocapReceiver[] receivers;
            lock (ActiveGate) receivers = ActiveReceivers.ToArray();
            foreach (var receiver in receivers)
            {
                try { receiver.Stop(); }
                catch (Exception) { }
            }
        }
    }
}
