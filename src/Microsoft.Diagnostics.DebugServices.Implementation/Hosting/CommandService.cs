// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace Microsoft.Diagnostics.DebugServices.Implementation
{
    /// <summary>
    /// Implements the ICommandService interface using System.CommandLine.
    /// </summary>
    public class CommandService : ICommandService
    {
        private readonly List<CommandGroup> _commandGroups = [];
        private readonly string _commandPrompt;

        /// <summary>
        /// Create an instance of the command processor;
        /// </summary>
        /// <param name="commandPrompt">command prompted used in help message</param>
        public CommandService(string commandPrompt = null)
        {
            _commandPrompt = commandPrompt ?? ">";

            // Create default command group (should always be last in this list)
            _commandGroups.Add(new CommandGroup(_commandPrompt));
        }

        /// <summary>
        /// Execute the command line and return the captured console output.
        /// </summary>
        /// <param name="commandLine">command line text</param>
        /// <param name="services">services for the command</param>
        /// <returns>Array of console output lines</returns>
        /// <exception cref="ArgumentException">empty command line</exception>
        /// <exception cref="CommandNotFoundException">command not found</exception>
        /// <exception cref="CommandParsingException ">parsing error</exception>
        /// <exception cref="DiagnosticsException">other errors</exception>
        public IReadOnlyList<string> ExecuteAndCapture(string commandLine, IServiceProvider services)
        {
            CaptureConsoleService consoleService = new();
            ServiceContainer serviceContainer = new(services);
            serviceContainer.AddService(consoleService);
            Execute(commandLine, services);
            return consoleService.OutputLines;
        }

        /// <summary>
        /// Parse and execute the command line.
        /// </summary>
        /// <param name="commandLine">command line text</param>
        /// <param name="services">services for the command</param>
        /// <exception cref="ArgumentException">empty command line</exception>
        /// <exception cref="CommandNotFoundException">command not found</exception>
        /// <exception cref="CommandParsingException ">parsing error</exception>
        /// <exception cref="DiagnosticsException">other errors</exception>
        public void Execute(string commandLine, IServiceProvider services)
        {
            string[] commandLineArray = CommandLineParser.SplitCommandLine(commandLine).ToArray();
            if (commandLineArray.Length <= 0)
            {
                throw new ArgumentException("Empty command line", nameof(commandLine));
            }
            string commandName = commandLineArray[0].Trim();
            Execute(commandName, commandLineArray, services);
        }

        /// <summary>
        /// Parse and execute the command.
        /// </summary>
        /// <param name="commandName">command name</param>
        /// <param name="commandArguments">command arguments/options</param>
        /// <param name="services">services for the command</param>
        /// <exception cref="ArgumentException">empty command name or arguments</exception>
        /// <exception cref="CommandNotFoundException">command not found</exception>
        /// <exception cref="CommandParsingException ">parsing error</exception>
        /// <exception cref="DiagnosticsException">other errors</exception>
        public void Execute(string commandName, string commandArguments, IServiceProvider services)
        {
            commandName = commandName.Trim();
            string[] commandLineArray = CommandLineParser.SplitCommandLine(commandName + " " + (commandArguments ?? "")).ToArray();
            if (commandLineArray.Length <= 0)
            {
                throw new ArgumentException("Empty command name or arguments", nameof(commandArguments));
            }
            Execute(commandName, commandLineArray, services);
        }

        /// <summary>
        /// Find, parse and execute the command.
        /// </summary>
        /// <param name="commandName">command name</param>
        /// <param name="commandLineArray">command line</param>
        /// <param name="services">services for the command</param>
        /// <exception cref="ArgumentException">empty command name</exception>
        /// <exception cref="CommandNotFoundException">command not found</exception>
        /// <exception cref="CommandParsingException ">parsing error</exception>
        /// <exception cref="DiagnosticsException">other errors</exception>
        private void Execute(string commandName, string[] commandLineArray, IServiceProvider services)
        {
            if (string.IsNullOrEmpty(commandName))
            {
                throw new ArgumentException("Empty command name", nameof(commandName));
            }
            List<string> messages = new();
            foreach (CommandGroup group in _commandGroups)
            {
                if (group.TryGetCommandHandler(commandName, out CommandHandler handler))
                {
                    try
                    {
                        if (handler.IsCommandSupported(group.Parser, services))
                        {
                            if (group.Execute(commandLineArray, services))
                            {
                                return;
                            }
                        }
                        if (handler.FilterInvokeMessage != null)
                        {
                            messages.Add(handler.FilterInvokeMessage);
                        }
                    }
                    catch (CommandNotFoundException ex)
                    {
                        messages.Add(ex.Message);
                    }
                }
            }
            if (messages.Count > 0)
            {
                throw new CommandNotFoundException(messages);
            }
            else
            {
                throw new CommandNotFoundException(commandName);
            }
        }

        /// <summary>
        /// Displays the help for a command
        /// </summary>
        /// <param name="services">service provider</param>
        /// <returns>command invocation and help enumeration</returns>
        public IEnumerable<(string Invocation, string Help)> GetAllCommandHelp(IServiceProvider services)
        {
            List<(string Invocation, string Help)> help = new();
            foreach (CommandGroup group in _commandGroups)
            {
                foreach (CommandHandler handler in group.CommandHandlers)
                {
                    try
                    {
                        if (!handler.Hidden && handler.IsCommandSupported(group.Parser, services))
                        {
                            string invocation = handler.HelpInvocation;
                            help.Add((invocation, handler.Help));
                        }
                    }
                    catch (CommandNotFoundException)
                    {
                    }
                }
            }
            return help;
        }

        /// <summary>
        /// Displays the detailed help for a command
        /// </summary>
        /// <param name="commandName">name of the command or alias</param>
        /// <param name="services">service provider</param>
        /// <param name="consoleWidth">the width to format the help or int.MaxValue</param>
        /// <returns>help text or null if not found</returns>
        public string GetDetailedHelp(string commandName, IServiceProvider services, int consoleWidth)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                throw new ArgumentNullException(nameof(commandName));
            }
            List<string> messages = new();
            foreach (CommandGroup group in _commandGroups)
            {
                if (group.TryGetCommand(commandName, out Command command))
                {
                    if (command.Action is CommandHandler handler)
                    {
                        try
                        {
                            if (handler.IsCommandSupported(group.Parser, services))
                            {
                                return group.GetDetailedHelp(command, services, consoleWidth);
                            }
                            if (handler.FilterInvokeMessage != null)
                            {
                                messages.Add(handler.FilterInvokeMessage);
                            }
                        }
                        catch (CommandNotFoundException ex)
                        {
                            messages.Add(ex.Message);
                        }
                    }
                }
            }
            if (messages.Count > 0)
            {
                return string.Concat(messages.Select(s => s + Environment.NewLine));
            }
            return null;
        }

        /// <summary>
        /// Enumerates all the command's name, help and aliases
        /// </summary>
        public IEnumerable<(string name, string help, IEnumerable<string> aliases)> Commands =>
            _commandGroups.SelectMany((group) => group.CommandHandlers).Select((handler) => (handler.Name, handler.Help, handler.Aliases));

        /// <summary>
        /// Add the commands and aliases attributes found in the type.
        /// </summary>
        /// <typeparam name="TCommand">Command implementation to register</typeparam>
        /// <param name="factory">function to create command instance</param>
        public void AddCommands<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods |
            DynamicallyAccessedMemberTypes.PublicProperties)] TCommand>(
            Func<IServiceProvider, TCommand> factory) where TCommand : class
        {
            if (factory is null)
            {
                throw new ArgumentNullException(nameof(factory));
            }
            Type type = typeof(TCommand);
            // Only look at the actual type and not any the base types for command attributes
            CommandAttribute[] commandAttributes = (CommandAttribute[])type.GetCustomAttributes(typeof(CommandAttribute), inherit: false);
            foreach (CommandAttribute commandAttribute in commandAttributes)
            {
                bool dup = true;
                foreach (CommandGroup group in _commandGroups)
                {
                    // If the group doesn't contain a duplicate command name, add it to that group
                    if (!group.Contains(commandAttribute.Name))
                    {
                        group.CreateCommand(type, commandAttribute, factory);
                        dup = false;
                        break;
                    }
                }
                // If this is a duplicate command, create a new group and add it to the beginning. The default group must be last.
                if (dup)
                {
                    CommandGroup group = new(_commandPrompt);
                    _commandGroups.Insert(0, group);
                    group.CreateCommand(type, commandAttribute, factory);
                }
            }
        }

        /// <summary>
        /// This groups like commands that may have the same name as another group or the default one.
        /// </summary>
        private sealed class CommandGroup : ICommandValueFactory
        {
            private Command _rootCommand;
            private readonly Dictionary<string, CommandHandler> _commandHandlers = new();
            private readonly ParseResult _emptyParseResult;

            /// <summary>
            /// Create an instance of the command processor;
            /// </summary>
            /// <param name="commandPrompt">command prompted used in help message</param>
            public CommandGroup(string commandPrompt = null)
            {
                _rootCommand = new Command(commandPrompt);

                // The actual ParseResult.Empty() has a bug in it where it tries to get the executable name
                // and nothing is returned under lldb on Linux causing an index out of range exception.
                _emptyParseResult = _rootCommand.Parse(Array.Empty<string>());
            }

            /// <summary>
            /// Parse and execute the command line.
            /// </summary>
            /// <param name="commandLine">command line text</param>
            /// <param name="services">services for the command</param>
            /// <returns>true if command was found and executed without error</returns>
            /// <exception cref="DiagnosticsException">parsing error</exception>
            internal bool Execute(IReadOnlyList<string> commandLine, IServiceProvider services)
            {
                IConsoleService consoleService = services.GetService<IConsoleService>();
                CommandLineConfiguration configuration = new(_rootCommand)
                {
                    Output = new ConsoleServiceWrapper(consoleService.Write),
                    Error = new ConsoleServiceWrapper(consoleService.WriteError)
                };
                if (services.GetService<IHost>()?.HostType is HostType.DbgEng or HostType.Lldb)
                {
                    // In a debugger, tokens such as @$t0 are expressions, not response files.
                    configuration.ResponseFileTokenReplacer = null;
                }

                // Parse the command line and invoke the command
                ParseResult parseResult = configuration.Parse(commandLine);

                if (parseResult.Errors.Count > 0)
                {
                    StringBuilder sb = new();
                    foreach (ParseError error in parseResult.Errors)
                    {
                        sb.AppendLine(error.Message);
                    }
                    string helpText = GetDetailedHelp(parseResult.CommandResult.Command, services, int.MaxValue);
                    throw new CommandParsingException(sb.ToString(), helpText);
                }
                else
                {
                    if (parseResult.CommandResult.Command is Command command)
                    {
                        if (command.Action is CommandHandler handler)
                        {
                            handler.Invoke(parseResult, services);
                            return true;
                        }
                    }
                }
                return false;
            }

            /// <summary>
            /// Returns all the command handler instances
            /// </summary>
            internal IEnumerable<CommandHandler> CommandHandlers => _commandHandlers.Values;

            internal Command Parser => _rootCommand;

            /// <summary>
            /// Returns true if command or command alias is found
            /// </summary>
            internal bool Contains(string commandName) => TryGetCommand(commandName, out _);

            /// <summary>
            /// Returns the command handler for the command or command alias
            /// </summary>
            /// <param name="commandName">command or alias</param>
            /// <param name="handler">handler instance</param>
            /// <returns>true if found</returns>
            internal bool TryGetCommandHandler(string commandName, out CommandHandler handler)
            {
                handler = null;
                if (TryGetCommand(commandName, out Command command))
                {
                    handler = command.Action as CommandHandler;
                }
                return handler != null;
            }

            /// <summary>
            /// Returns the command instance for the command or command alias
            /// </summary>
            /// <param name="commandName">command or alias</param>
            /// <param name="command">command instance</param>
            /// <returns>true if found</returns>
            internal bool TryGetCommand(string commandName, out Command command)
            {
                command = _rootCommand.Subcommands.FirstOrDefault(cmd => cmd.Name == commandName || cmd.Aliases.Contains(commandName));
                return command != null;
            }

            /// <summary>
            /// Add the command and aliases attributes found in the type/command attribute.
            /// </summary>
            /// <param name="type">Command type to search</param>
            /// <param name="commandAttribute">command attribute</param>
            /// <param name="factory">function to create command instance</param>
            internal void CreateCommand(
                [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicProperties)] Type type,
                CommandAttribute commandAttribute, Func<IServiceProvider, object> factory)
            {
                Command command = new(commandAttribute.Name, commandAttribute.Help);
                List<(PropertyInfo, Argument)> arguments = new();
                List<(PropertyInfo, Option)> options = new();

                foreach (string alias in commandAttribute.Aliases)
                {
                    command.Aliases.Add(alias);
                }

                foreach (PropertyInfo property in type.GetProperties().Where(p => p.CanWrite))
                {
                    ArgumentAttribute argumentAttribute = (ArgumentAttribute)property.GetCustomAttributes(typeof(ArgumentAttribute), inherit: false).SingleOrDefault();
                    if (argumentAttribute != null)
                    {
                        ArgumentArity arity = property.PropertyType.IsArray ? ArgumentArity.ZeroOrMore : ArgumentArity.ZeroOrOne;

                        Argument argument = (Argument)argumentAttribute.Create(
                            this,
                            property.PropertyType,
                            argumentAttribute.Name ?? property.Name.ToLowerInvariant());

                        argument.Description = argumentAttribute.Help;
                        argument.Arity = arity;

                        command.Arguments.Add(argument);
                        arguments.Add((property, argument));
                    }
                    else
                    {
                        OptionAttribute optionAttribute = (OptionAttribute)property.GetCustomAttributes(typeof(OptionAttribute), inherit: false).SingleOrDefault();
                        if (optionAttribute != null)
                        {
                            Option option = (Option)optionAttribute.Create(
                                this,
                                property.PropertyType,
                                optionAttribute.Name ?? BuildOptionAlias(property.Name));

                            option.Description = optionAttribute.Help;

                            command.Options.Add(option);
                            options.Add((property, option));
                        }
                    }
                }

                CommandHandler handler = new(commandAttribute, arguments, options, type, factory);
                _commandHandlers.Add(command.Name, handler);
                command.Action = handler;
                _rootCommand.Subcommands.Add(command);

                // Build or re-build parser instance after this command is added
            }

            object ICommandValueFactory.CreateArgument<T>(string name) => new Argument<T>(name);

            object ICommandValueFactory.CreateOption<T>(string name, string[] aliases) => new Option<T>(name, aliases);

            [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Legacy attributes report a clear error when runtime generic instantiation is unavailable.")]
            [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "Legacy attributes are supported only on JIT hosts where the constructed type is retained.")]
            object ICommandValueFactory.CreateArgument(Type type, string name)
            {
                try
                {
                    Type argumentType = typeof(Argument<>).MakeGenericType(type);
                    ConstructorInfo constructor = argumentType.GetConstructor([typeof(string)]);
                    if (constructor is null)
                    {
                        throw CreateLegacyAttributeException(nameof(ArgumentAttribute), null);
                    }
                    return constructor.Invoke([name]);
                }
                catch (NotSupportedException ex)
                {
                    throw CreateLegacyAttributeException(nameof(ArgumentAttribute), ex);
                }
            }

            [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Legacy attributes report a clear error when runtime generic instantiation is unavailable.")]
            [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "Legacy attributes are supported only on JIT hosts where the constructed type is retained.")]
            object ICommandValueFactory.CreateOption(Type type, string name, string[] aliases)
            {
                try
                {
                    Type optionType = typeof(Option<>).MakeGenericType(type);
                    ConstructorInfo constructor = optionType.GetConstructor([typeof(string), typeof(string[])]);
                    if (constructor is null)
                    {
                        throw CreateLegacyAttributeException(nameof(OptionAttribute), null);
                    }
                    return constructor.Invoke([name, aliases]);
                }
                catch (NotSupportedException ex)
                {
                    throw CreateLegacyAttributeException(nameof(OptionAttribute), ex);
                }
            }

            private static NotSupportedException CreateLegacyAttributeException(string attributeName, Exception innerException)
            {
                return new NotSupportedException(
                    $"The non-generic {attributeName} requires dynamic code. Recompile the command using {attributeName}<T>.",
                    innerException);
            }

            internal string GetDetailedHelp(Command command, IServiceProvider services, int windowWidth)
            {
                StringWriter console = new();

                // Get the command help
                HelpBuilder helpBuilder = new(maxWidth: windowWidth);
                HelpContext helpContext = new(helpBuilder, command, console, _emptyParseResult);
                helpBuilder.Write(helpContext);

                // Get the detailed help if any
                if (TryGetCommandHandler(command.Name, out CommandHandler handler))
                {
                    string helpText = handler.GetDetailedHelp(Parser, services);
                    if (helpText is not null)
                    {
                        console.Write(helpText);
                    }
                }

                return console.ToString();
            }

            private static string BuildOptionAlias(string parameterName)
            {
                if (string.IsNullOrWhiteSpace(parameterName))
                {
                    throw new ArgumentException("Value cannot be null or whitespace.", nameof(parameterName));
                }
                return parameterName.Length > 1 ? $"--{parameterName.ToKebabCase()}" : $"-{parameterName.ToLowerInvariant()}";
            }
        }

        /// <summary>
        /// The normal command handler.
        /// </summary>
        private sealed class CommandHandler : SynchronousCommandLineAction
        {
            private readonly CommandAttribute _commandAttribute;
            private readonly IEnumerable<(PropertyInfo Property, Argument Argument)> _arguments;
            private readonly IEnumerable<(PropertyInfo Property, Option Option)> _options;

            private readonly Func<IServiceProvider, object> _factory;
            private readonly MethodInfo _methodInfo;
            private readonly MethodInfo _methodInfoHelp;
            private readonly MethodInfo _methodInfoFilter;
            private readonly FilterInvokeAttribute _filterInvokeAttribute;

            public CommandHandler(
                CommandAttribute commandAttribute,
                IEnumerable<(PropertyInfo, Argument)> arguments,
                IEnumerable<(PropertyInfo, Option)> options,
                [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type,
                Func<IServiceProvider, object> factory)
            {
                _commandAttribute = commandAttribute;
                _arguments = arguments;
                _options = options;
                _factory = factory;

                // Now search for the command, help and filter attributes in the command type
                foreach (MethodInfo methodInfo in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy))
                {
                    if (methodInfo.GetCustomAttribute<CommandInvokeAttribute>() != null)
                    {
                        if (_methodInfo != null)
                        {
                            throw new ArgumentException($"Multiple CommandInvokeAttribute's found in {type}");
                        }
                        _methodInfo = methodInfo;
                    }
                    if (methodInfo.GetCustomAttribute<HelpInvokeAttribute>() != null)
                    {
                        if (_methodInfoHelp != null)
                        {
                            throw new ArgumentException($"Multiple HelpInvokeAttribute's found in {type}");
                        }
                        if (methodInfo.ReturnType != typeof(string))
                        {
                            throw new ArgumentException($"HelpInvokeAttribute doesn't return string in {type}");
                        }
                        _methodInfoHelp = methodInfo;
                    }
                    FilterInvokeAttribute filterInvokeAttribute = methodInfo.GetCustomAttribute<FilterInvokeAttribute>();
                    if (filterInvokeAttribute != null)
                    {
                        if (methodInfo.ReturnType != typeof(bool))
                        {
                            throw new ArgumentException($"FilterInvokeAttribute doesn't return bool in {type}");
                        }
                        if (_methodInfoFilter != null)
                        {
                            if (methodInfo.DeclaringType == _methodInfoFilter.DeclaringType)
                            {
                                throw new ArgumentException($"Multiple FilterInvokeAttribute's found in {type}");
                            }
                            if (!methodInfo.DeclaringType.IsSubclassOf(_methodInfoFilter.DeclaringType))
                            {
                                continue;
                            }
                        }
                        _filterInvokeAttribute = filterInvokeAttribute;
                        _methodInfoFilter = methodInfo;
                    }
                    if (methodInfo == _methodInfo || methodInfo == _methodInfoHelp || methodInfo == _methodInfoFilter)
                    {
                        if (methodInfo.ContainsGenericParameters ||
                            methodInfo.GetParameters().Any(parameter => parameter.ParameterType.IsByRef || parameter.ParameterType.IsPointer))
                        {
                            throw new ArgumentException($"Command method {methodInfo.Name} in {type} must be non-generic and cannot take by-reference or pointer parameters.");
                        }
                    }
                }
                if (_methodInfo == null)
                {
                    throw new ArgumentException($"No command invoke method found in {type}");
                }
            }

            /// <summary>
            /// Returns the command name
            /// </summary>
            internal string Name => _commandAttribute.Name;

            /// <summary>
            /// Returns the command's help text
            /// </summary>
            internal string Help => _commandAttribute.Help;

            /// <summary>
            /// When true, the command is omitted from the help command's command list, but
            /// remains registered and invocable.
            /// </summary>
            internal bool Hidden => _commandAttribute.Hidden;

            /// <summary>
            /// Filter invoke message or null if no attribute or message
            /// </summary>
            internal string FilterInvokeMessage => _filterInvokeAttribute?.Message;

            /// <summary>
            /// Returns the list of the command's aliases.
            /// </summary>
            internal IEnumerable<string> Aliases => _commandAttribute.Aliases;

            /// <summary>
            /// Returns the list of arguments
            /// </summary>
            internal IEnumerable<Argument> Arguments => _arguments.Select((a) => a.Argument);

            /// <summary>
            /// Returns true is the command is supported by the command filter. Calls the FilterInvokeAttribute marked method.
            /// </summary>
            internal bool IsCommandSupported(Command parser, IServiceProvider services) => _methodInfoFilter == null || (bool)Invoke(_methodInfoFilter, context: null, parser, services);

            /// <summary>
            /// Execute the command synchronously.
            /// </summary>
            /// <param name="context">invocation context</param>
            /// <param name="services">service provider</param>
            internal void Invoke(ParseResult context, IServiceProvider services) => Invoke(_methodInfo, context, (Command)context.RootCommandResult.Command, services);

            public override int Invoke(ParseResult parseResult) => throw new NotImplementedException();

            /// <summary>
            /// Return the various ways the command can be invoked. For building the help text.
            /// </summary>
            internal string HelpInvocation
            {
                get
                {
                    IEnumerable<string> rawAliases = new string[] { Name }.Concat(Aliases);
                    string invocation = string.Join(", ", rawAliases);
                    foreach (Argument argument in Arguments)
                    {
                        string argumentDescriptor = argument.Name;
                        if (!string.IsNullOrWhiteSpace(argumentDescriptor))
                        {
                            invocation = $"{invocation} <{argumentDescriptor}>";
                        }
                    }
                    return invocation;
                }
            }

            /// <summary>
            /// Executes the command's help invoke function if exists
            /// </summary>
            /// <param name="parser">parser instance</param>
            /// <param name="services">service provider</param>
            /// <returns>true help called, false no help function</returns>
            internal string GetDetailedHelp(Command parser, IServiceProvider services)
            {
                if (_methodInfoHelp == null)
                {
                    return null;
                }
                // The InvocationContext is null so the options and arguments in the
                // command instance created are not set. The context for the command
                // requesting help (either the help command or some other command using
                // --help) won't work for the command instance that implements it's own
                // help (SOS command).
                string help = (string)Invoke(_methodInfoHelp, context: null, parser, services);

                // Replace "{prompt}" with the host debugger's prompt
                string prompt = services.GetService<IHost>().HostType switch
                {
                    HostType.Lldb => "(lldb) ",
                    HostType.DbgEng => "0:000> !",
                    _ => "> "
                };
                return help.Replace("{prompt}", prompt);
            }

            private object Invoke(MethodInfo methodInfo, ParseResult context, Command parser, IServiceProvider services)
            {
                object instance = null;
                if (!methodInfo.IsStatic)
                {
                    instance = CreateCommand(context, parser, services);
                }
                return Utilities.Invoke(methodInfo, instance, services);
            }

            private object CreateCommand(ParseResult context, Command parser, IServiceProvider services)
            {
                object command = _factory(services) ?? throw new DiagnosticsException($"The factory for command {Name} returned null.");
                SetProperties(context, parser, command);
                return command;
            }

            private void SetProperties(ParseResult contextParseResult, Command parser, object instance)
            {
                ParseResult defaultParseResult = null;

                // Parse the default options if any
                string defaultOptions = _commandAttribute.DefaultOptions;
                if (defaultOptions != null)
                {
                    List<string> commandLine = new() { Name };
                    commandLine.AddRange(CommandLineParser.SplitCommandLine(defaultOptions));
                    defaultParseResult = parser.Parse(commandLine);
                }

                // Now initialize the option properties from the default and command line options
                foreach ((PropertyInfo Property, Option Option) option in _options)
                {
                    object value = option.Property.GetValue(instance);

                    if (defaultParseResult != null)
                    {
                        OptionResult defaultOptionResult = defaultParseResult.GetResult(option.Option);
                        if (defaultOptionResult != null)
                        {
                            value = defaultOptionResult.GetValueOrDefault<object>();
                        }
                    }
                    if (contextParseResult != null)
                    {
                        OptionResult optionResult = contextParseResult.GetResult(option.Option);
                        if (optionResult != null)
                        {
                            value = optionResult.GetValueOrDefault<object>();
                        }
                    }

                    option.Property.SetValue(instance, value);
                }

                // Initialize any argument properties from the default and command line arguments
                foreach ((PropertyInfo Property, Argument Argument) argument in _arguments)
                {
                    object value = argument.Property.GetValue(instance);

                    List<string> array = null;
                    if (argument.Property.PropertyType.IsArray && argument.Property.PropertyType.GetElementType() == typeof(string))
                    {
                        array = new List<string>();
                        if (value is IEnumerable<string> entries)
                        {
                            array.AddRange(entries);
                        }
                    }

                    if (defaultParseResult != null)
                    {
                        ArgumentResult defaultArgumentResult = defaultParseResult.GetResult(argument.Argument);
                        if (defaultArgumentResult != null)
                        {
                            value = defaultArgumentResult.GetValueOrDefault<object>();
                            if (array != null && value is IEnumerable<string> entries)
                            {
                                array.AddRange(entries);
                            }
                        }
                    }
                    if (contextParseResult != null)
                    {
                        ArgumentResult argumentResult = contextParseResult.GetResult(argument.Argument);
                        if (argumentResult != null)
                        {
                            value = argumentResult.GetValueOrDefault<object>();
                            if (array != null && value is IEnumerable<string> entries)
                            {
                                array.AddRange(entries);
                            }
                        }
                    }

                    argument.Property.SetValue(instance, array != null ? array.ToArray() : value);
                }
            }
        }

        internal sealed class ConsoleServiceWrapper : TextWriter
        {
            private Action<string> _write;

            public ConsoleServiceWrapper(Action<string> write) => _write = write;

            public override void Write(string value) => _write.Invoke(value);

            public override Encoding Encoding => throw new NotImplementedException();
        }
    }
}
