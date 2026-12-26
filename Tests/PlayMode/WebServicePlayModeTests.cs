using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Web;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests.PlayMode
{
    public sealed class WebServicePlayModeTests
    {
        private HttpListener _server;
        private string _url;
        private WebService _web;
        private string _file;
        private int _requests;

        [SetUp]
        public void SetUp()
        {
            _requests = 0;
            _web = new WebService();
            _file = Path.Combine(Application.temporaryCachePath, "GameCoreWeb_" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            _web.Dispose();
            _server?.Close();
            if (File.Exists(_file)) File.Delete(_file);
        }

        private void Serve(Action<HttpListenerResponse> respond)
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            _url = $"http://127.0.0.1:{port}/";
            _server = new HttpListener();
            _server.Prefixes.Add(_url);
            _server.Start();
            var server = _server;
            new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        var context = server.GetContext();
                        Interlocked.Increment(ref _requests);
                        try { respond(context.Response); }
                        catch (Exception) { /* the client went away */ }
                    }
                }
                catch (Exception) { /* server closed */ }
            }) { IsBackground = true }.Start();
        }

        [UnityTest]
        public IEnumerator PostJson_IsSentOnce_UnlessRetriesAreAskedFor() => UniTask.ToCoroutine(async () =>
        {
            Serve(response => { response.StatusCode = 500; response.Close(); });

            await _web.PostJsonAsync<string, string>(_url, "claim");
            Assert.AreEqual(1, _requests);

            await _web.PostJsonAsync<string, string>(_url, "claim", new WebRequestOptions { MaxRetries = 1 });
            Assert.AreEqual(3, _requests);
        });

        [UnityTest]
        public IEnumerator DownloadFile_SlowButMoving_IsNotCutOff() => UniTask.ToCoroutine(async () =>
        {
            Serve(response =>
            {
                response.ContentLength64 = 6 * 1024;
                for (int i = 0; i < 6; i++)
                {
                    response.OutputStream.Write(new byte[1024], 0, 1024);
                    response.OutputStream.Flush();
                    Thread.Sleep(400);
                }
                response.Close();
            });

            Assert.IsTrue(await _web.DownloadFileAsync(_url, _file, options: new WebRequestOptions { TimeoutSeconds = 1f }));
            Assert.AreEqual(6 * 1024, new FileInfo(_file).Length);
        });

        [UnityTest]
        public IEnumerator DownloadFile_Stalled_GivesUp() => UniTask.ToCoroutine(async () =>
        {
            Serve(response =>
            {
                response.ContentLength64 = 2048;
                response.OutputStream.Write(new byte[1024], 0, 1024);
                response.OutputStream.Flush();
                Thread.Sleep(5000);
            });

            float start = Time.realtimeSinceStartup;
            Assert.IsFalse(await _web.DownloadFileAsync(_url, _file, options: new WebRequestOptions { TimeoutSeconds = 1f }));
            Assert.Less(Time.realtimeSinceStartup - start, 4f);
            Assert.IsFalse(File.Exists(_file));
        });
    }
}
