using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SpireHands
{
    /// <summary>One request handed from a socket thread to the Unity main thread.</summary>
    internal sealed class Job
    {
        public Func<string> Work;
        public string Result;
        public Exception Error;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
    }

    /// <summary>Runs queued jobs on the main thread (Unity API is not thread safe).</summary>
    public sealed class MainThreadPump : MonoBehaviour
    {
        internal static readonly ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();

        private void Update()
        {
            int budget = 8; // never stall a frame on a backlog
            while (budget-- > 0 && Queue.TryDequeue(out var job))
            {
                try { job.Result = job.Work(); }
                catch (Exception e) { job.Error = e; }
                finally { job.Done.Set(); }
            }
        }

        private void OnDestroy() => TcpHost.Stop();
    }

    /// <summary>
    /// Tiny line protocol on 127.0.0.1:47311.
    ///   ping   -> {"ok":true,...}
    ///   dump   -> live state snapshot
    /// One request per line, one JSON reply per line.
    /// </summary>
    internal static class TcpHost
    {
        public const int Port = 47311;

        private static TcpListener _listener;
        private static Thread _acceptThread;
        private static volatile bool _running;

        public static void Start()
        {
            if (_running) return;
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                _running = true;
                _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "SpireHands-accept" };
                _acceptThread.Start();
                Debug.Log($"[SpireHands] listening on tcp://127.0.0.1:{Port}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[SpireHands] failed to bind {Port}: {e}");
            }
        }

        public static void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch { /* ignore */ }
            _listener = null;
        }

        private static void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { break; }
                var t = new Thread(() => Serve(client)) { IsBackground = true, Name = "SpireHands-client" };
                t.Start();
            }
        }

        private static void Serve(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    var op = parts[0];
                    var args = parts.Skip(1).ToArray();
                    writer.WriteLine(RunOnMain(() => Handle(op, args)));
                }
            }
        }

        private static string Handle(string op, string[] args)
        {
            if (op.Equals("dump", StringComparison.OrdinalIgnoreCase)) return Dump();
            if (op.Equals("ping", StringComparison.OrdinalIgnoreCase)) return Ping(op);
            try
            {
                var result = Actions.Dispatch(op, args);
                if (Actions.IsAction(op))
                    Debug.Log($"[SpireHands] {op} {string.Join(" ", args)} -> ok={result.GetValueOrDefault("ok")}");
                return MiniJson.Write(result);
            }
            catch (Exception e)
            {
                return "{\"ok\":false,\"error\":" + MiniJson.Write(e.GetType().Name + ": " + e.Message) + "}";
            }
        }

        private static string RunOnMain(Func<string> work)
        {
            var job = new Job { Work = work };
            MainThreadPump.Queue.Enqueue(job);
            if (!job.Done.Wait(3000))
                return "{\"ok\":false,\"error\":\"main thread busy\"}";
            if (job.Error != null)
                return "{\"ok\":false,\"error\":" + MiniJson.Write(job.Error.GetType().Name + ": " + job.Error.Message) + "}";
            return job.Result;
        }

        private static string Ping(string op)
        {
            var d = new Dictionary<string, object>
            {
                ["ok"] = true,
                ["pong"] = true,
                ["mod"] = "spirehands",
                ["version"] = "0.1.0",
                ["op"] = op,
                ["store_loaded"] = R.Static("PlayerStore", "instance") != null,
            };
            return MiniJson.Write(d);
        }

        private static string Dump()
        {
            try { return MiniJson.Write(StateDumper.Dump()); }
            catch (Exception e)
            {
                return "{\"ok\":false,\"error\":" + MiniJson.Write(e.GetType().Name + ": " + e.Message) + "}";
            }
        }
    }

    /// <summary>Mod entry point (the loader discovers IMod implementations).</summary>
    public sealed class SpireHandsEntry : IMod
    {
        private GameObject _go;

        public void Init(ModManifest manifest)
        {
            Debug.Log("[SpireHands] init");
        }

        public void OnEnable()
        {
            if (_go == null)
            {
                _go = new GameObject("SpireHands");
                UnityEngine.Object.DontDestroyOnLoad(_go);
                _go.AddComponent<MainThreadPump>();
            }
            TcpHost.Start();
        }

        public void OnDisable()
        {
            TcpHost.Stop();
            if (_go != null)
            {
                UnityEngine.Object.Destroy(_go);
                _go = null;
            }
            Debug.Log("[SpireHands] disabled");
        }
    }
}
