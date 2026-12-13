using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.Web
{
    public sealed class WebModuleInstaller : IModuleInstaller
    {
        private readonly string _cacheSubFolder;

        public WebModuleInstaller(string cacheSubFolder = "GameCoreWebCache")
        {
            _cacheSubFolder = cacheSubFolder;
        }

        public void Install(ServiceContainer container)
        {
            container.RegisterSingleton<IWebService>(scope =>
            {
                scope.TryResolve<ILogService>(out var log);
                return new WebService(log, _cacheSubFolder);
            });
        }
    }
}
