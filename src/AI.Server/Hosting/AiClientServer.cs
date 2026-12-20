namespace AI.Server.Hosting;

using Endpoints;
using Infrastructure.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed class AiClientServer(
    ServerOptions options,
    AI.Application.IBrowserSessions browsers,
    IDataDirectoryLock dataDirectoryLock,
    IHostAddressFile addressFile,
    ILoggerProvider fileLogger,
    IApiExceptionHandler exceptionHandler,
    IUserScopeMiddleware userScope,
    IWebClientHost webClient,
    IEnumerable<IEndpointModule> endpoints) : IAiClientServer
{
    public async Task<IRunningServer> StartAsync(IServiceProviderFactory<IServiceCollection> services, CancellationToken cancellationToken)
    {
        // Taken first and held for the server's lifetime: nothing may read or write the data
        // directory before it is certain that no other process does.
        var directoryLock = dataDirectoryLock.Acquire();
        WebApplication? started = null;
        try
        {
            var app = Build(services);
            await app.StartAsync(cancellationToken);
            started = app;
            // Published only once the port is bound, so the address in the file is the real one,
            // and only by the holder of the lock, so the file names the server that owns the data.
            var address = new Uri(app.Urls.First());
            browsers.SetHostPorts(app.Urls.Select(url => new Uri(url).Port));
            var publication = await addressFile.PublishAsync(address, cancellationToken);
            return new RunningServer(app, address, publication, directoryLock);
        }
        catch
        {
            // A server that started but could not publish its address is stopped, not left
            // listening without the lock it is about to lose.
            if (started is not null)
            {
                await started.StopAsync(CancellationToken.None);
                await started.DisposeAsync();
            }

            directoryLock.Dispose();
            throw;
        }
    }

    private WebApplication Build(IServiceProviderFactory<IServiceCollection> services)
    {
        if (options.PublicWeb && (options.Urls is null || options.Urls.Split(';').Any(url =>
                !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttp
                || !uri.IsLoopback)))
        {
            throw new InvalidOperationException("Public Web mode must listen on HTTP loopback only.");
        }

        // A grant sent to plain HTTP could be read on the network; only a Web dev server on this
        // computer may use it.
        var publicOrigin = options.PublicOrigin.TrimEnd('/');
        if (options.PublicWeb && (!Uri.TryCreate(publicOrigin, UriKind.Absolute, out var originUri)
                || originUri.GetLeftPart(UriPartial.Authority) != publicOrigin
                || (originUri.Scheme != Uri.UriSchemeHttps && !(originUri.Scheme == Uri.UriSchemeHttp && originUri.IsLoopback))))
        {
            throw new InvalidOperationException("The public Web origin must be an HTTPS origin, or an HTTP loopback origin for development.");
        }

        // The command line has already been parsed into `options`; ASP.NET gets no arguments, so
        // there is exactly one parser. appsettings.json and environment variables still apply.
        // Content lives next to the executable, not in whatever directory it was started from: a
        // desktop app launched from a shortcut has an arbitrary working directory.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory
        });
        if (options.Urls is { } urls)
        {
            builder.WebHost.UseUrls(urls);
        }

        if (options.ServeWeb)
        {
            webClient.Configure(builder);
        }

        if (!options.StopOnProcessSignals)
        {
            builder.Services.AddSingleton<IHostLifetime, EmbeddedHostLifetime>();
        }

        // The file logger comes from the same composition as the repositories, so logs and data
        // are rooted in the same directory by construction.
        builder.Logging.AddProvider(fileLogger);
        builder.Services.AddHostedService<ChatRunHostedService>();
        builder.Services.AddHostedService<ILocalModelService>(provider => provider.GetRequiredService<ILocalModelService>());
        builder.Services.AddHostedService<AI.Updates.IHostUpdateService>(provider =>
        {
            var updates = provider.GetRequiredService<AI.Updates.IHostUpdateService>();
            updates.Shutdown = provider.GetRequiredService<IHostApplicationLifetime>().StopApplication;
            return updates;
        });
        builder.Host.UseServiceProviderFactory(services);

        // The frontend's dev server runs on its own origin (default http://localhost:52174), so
        // every API request from it needs an explicit CORS allowlist. Origins are listed in
        // appsettings.json under `Cors:AllowedOrigins`; defaults come from
        // appsettings.Development.json. A UI served by this server shares its origin and needs none.
        // We deliberately avoid `AllowAnyOrigin` — the SPA needs a real origin so credentials and
        // SSE can be added later without rewriting the policy.
        var corsOrigins = builder.Configuration
            .GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (options.PublicWeb)
        {
            corsOrigins = [.. corsOrigins, publicOrigin];
        }
        builder.Services.AddCors(cors =>
        {
            cors.AddDefaultPolicy(policy => policy
                .WithOrigins(corsOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .WithExposedHeaders("Content-Disposition"));
        });

        var app = builder.Build();
        app.Use(exceptionHandler.InvokeAsync);

        if (options.PublicWeb)
        {
            app.Use(async (context, next) =>
            {
                if (context.Request.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]"))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                await next(context);
            });
        }

        // CORS runs before endpoint routing so preflight OPTIONS requests are handled before any
        // endpoint binding refuses to route them. WebApplication wires the rest of the pipeline itself.
        app.UseCors();

        if (options.PublicWeb)
        {
            app.Use(async (context, next) =>
            {
                var origin = context.Request.Headers.Origin.ToString();
                if (origin.Length > 0)
                {
                    var localOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
                    if (string.Equals(origin, publicOrigin, StringComparison.OrdinalIgnoreCase))
                    {
                        // Health says only whether a compatible Host runs; pairing exchanges a
                        // one-time code that only a browser the Host opened itself can know.
                        if (context.Request.Path.StartsWithSegments("/api")
                            && !context.Request.Path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)
                            && !context.Request.Path.Equals("/api/bridge/pair", StringComparison.OrdinalIgnoreCase))
                        {
                            var authorization = context.Request.Headers.Authorization.ToString();
                            var token = authorization.StartsWith("Bearer ", StringComparison.Ordinal)
                                ? authorization[7..]
                                : null;
                            if (!app.Services.GetRequiredService<IBrowserAccessService>().Allows(token))
                            {
                                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                return;
                            }
                        }
                    }
                    else if (!string.Equals(origin, localOrigin, StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                }
                else if (context.Request.Path.StartsWithSegments("/api")
                         && string.Equals(context.Request.Headers["Sec-Fetch-Site"], "cross-site", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                await next(context);
            });
        }

        // After the origin and bridge checks: only an accepted request is given a user.
        app.Use(userScope.InvokeAsync);

        foreach (var module in endpoints)
        {
            module.Map(app);
        }

        if (options.ServeWeb)
        {
            webClient.Map(app);
        }

        return app;
    }

    private sealed class RunningServer(WebApplication app, Uri address, IAsyncDisposable publication, IDisposable directoryLock)
        : IRunningServer
    {
        public Uri Address => address;

        public Task WaitForShutdownAsync(CancellationToken cancellationToken) => app.WaitForShutdownAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            try
            {
                // Withdrawn first, so no client finds a server that is already stopping.
                await publication.DisposeAsync();
                await app.StopAsync();
                await app.DisposeAsync();
            }
            finally
            {
                directoryLock.Dispose();
            }
        }
    }
}
