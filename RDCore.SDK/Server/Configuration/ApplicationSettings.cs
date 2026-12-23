using Microsoft.Extensions.Configuration;
using RDCore.SDK.Platform;

namespace RDCore.SDK.Server.Configuration;

/// <summary>
/// The configuration a platform application reads its settings from, with its layers in the order <see cref="AppHost{TApp}"/> has them.
/// </summary>
public static class ApplicationSettingsConfiguration
{
    /// <summary>
    /// Reads the configuration of this process as a platform application, for a process that has no <see cref="AppHost{TApp}"/>, such as a program that
    /// <c>rdc build</c> wrote.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A setting is the one of the last of these layers that says it:
    /// </para>
    /// <list type="number">
    /// <item><description>the environment variables that begin with <c>DOTNET_</c>, without that prefix;</description></item>
    /// <item><description>the platform's settings file (<see cref="IPlatformEnvironment.SettingsPath"/>);</description></item>
    /// <item><description><c>appsettings.json</c> in the folder of the application (<see cref="AppContext.BaseDirectory"/>), then
    /// <c>appsettings.&lt;environment&gt;.json</c>, where the environment is <c>DOTNET_ENVIRONMENT</c>'s, or <c>Production</c>;</description></item>
    /// <item><description>the user's settings (<see cref="UserSettingsStore"/>);</description></item>
    /// <item><description>the environment variables, such as <c>Configuration__Server__TraceLevel</c>;</description></item>
    /// <item><description>the platform's settings file again, for the settings only the platform sets (<see cref="SettingReach.Platform"/>): the file's
    /// value, or the setting's default.</description></item>
    /// </list>
    /// <para>
    /// The command line and the settings of a workspace are not among them: a caller that has either adds it to a configuration of its own
    /// (<see cref="WorkspaceSettingsConfiguration.AddWorkspaceSettings"/>). Neither are the user secrets .NET reads in a development environment.
    /// </para>
    /// <para>
    /// The files are read when this is called, and not again. A file that is not there sets nothing, and neither does a platform's or a user's file that
    /// cannot be read. Name the platform root first (<see cref="PlatformEnvironment.ApplyRoot"/>) in a process that is not given one.
    /// </para>
    /// </remarks>
    /// <param name="schema">The settings of the application: <see cref="SettingsSchema.Platform"/> for one with none of its own.</param>
    /// <returns>The configuration. The platform's settings are under <see cref="SettingsSchema.Root"/>.</returns>
    /// <exception cref="InvalidDataException">An <c>appsettings</c> file is not valid JSON.</exception>
    /// <exception cref="PlatformRootNotGivenException">The process was given no platform root.</exception>
    public static IConfigurationRoot Read(SettingsSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        // the layers the generic host's builder makes for AppHost, in its order.
        var environment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 } named ? named : "Production";
        return new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddEnvironmentVariables("DOTNET_")
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddEnvironmentVariables()
            .AddPlatformAndUserSettings(schema)
            .Build();
    }

    // what the platform adds to the layers of the generic host: the one place that says where, for AppHost and for Read. The builder has the others already.
    internal static IConfigurationBuilder AddPlatformAndUserSettings(this IConfigurationBuilder builder, SettingsSchema schema)
        => builder
            .AddPlatformSettings(PlatformEnvironment.Default.SettingsPath, schema)
            .AddUserSettings(UserSettingsStore.PathIn(PlatformEnvironment.Default), schema);
}
