// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;
using System.Linq;
using System.Net.Http;

namespace AspWebApp
{
    public class Program
    {
        public static void Main(string[] args)
        {
            using (IHost host = CreateHostBuilder(args).Build())
            {
                host.Start();

                using (var client = new HttpClient())
                {
                    IServer server = host.Services.GetRequiredService<IServer>();
                    IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()
                        ?? throw new InvalidOperationException("Kestrel did not expose its bound server addresses.");
                    string url = addresses.Addresses.Single();
                    Console.WriteLine($"Starting request to {url}");
                    try
                    {
                        using HttpResponseMessage response = client.GetAsync(url).GetAwaiter().GetResult();
                    }
                    catch (HttpRequestException ex)
                    {
                        Console.WriteLine(ex.ToString());
                    }
                }

                host.StopAsync().GetAwaiter().GetResult();
            }
        }

        public static IHostBuilder CreateHostBuilder(string[] args) => 
            Host.CreateDefaultBuilder(args).ConfigureWebHostDefaults(webBuilder => { 
                webBuilder
                    .UseUrls("http://127.0.0.1:0")
                    .UseStartup<Startup>(); 
            });
    }
}
