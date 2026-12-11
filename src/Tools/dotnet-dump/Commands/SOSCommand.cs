// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Linq;
using Microsoft.Diagnostics.DebugServices;
using Microsoft.Diagnostics.DebugServices.Implementation;
using SOS.Hosting;

namespace Microsoft.Diagnostics.Tools.Dump
{
    [Command(Name = "sos", Aliases = new string[] { "ext" }, Help = "Executes various SOS debugging commands.")]
    public class SOSCommand : CommandBase
    {
        public SOSCommand(IServiceProvider services, CommandService commandService, SOSHost sosHost = null)
            : base(services)
        {
            CommandService = commandService;
            SOSHost = sosHost;
        }

        public CommandService CommandService { get; }

        public SOSHost SOSHost { get; }

        [Argument<string[]>(Name = "command_and_arguments", Help = "SOS command and arguments.")]
        public string[] Arguments { get; set; }

        public override void Invoke()
        {
            string command;
            string arguments;
            if (Arguments != null && Arguments.Length > 0)
            {
                command = Arguments[0];
                arguments = string.Concat(Arguments.Skip(1).Select((arg) => arg + " ")).Trim();
            }
            else
            {
                command = "help";
                arguments = null;
            }
            try
            {
                CommandService.Execute(command.ToLowerInvariant(), arguments, Services);
            }
            catch (CommandNotFoundException)
            {
                if (SOSHost is null)
                {
                    throw;
                }
                SOSHost.ExecuteCommand(command, arguments);
            }
        }
    }
}
