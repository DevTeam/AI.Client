namespace AI.Server.Hosting;

using AI.Application.Settings;
using AI.Updates;

public sealed class AppHostStatus(IHostDescriptor host, ILocalModelService localModel, IHostUpdateService updates)
    : IAppHostStatus
{
    public AppHostStatusView Read()
    {
        var state = updates.Manager.State;
        return new AppHostStatusView(host.ProductName, host.Version, host.BuildId, localModel.Status,
            state.Phase, state.LastChecked, state.Release?.Version, state.Supported);
    }
}
