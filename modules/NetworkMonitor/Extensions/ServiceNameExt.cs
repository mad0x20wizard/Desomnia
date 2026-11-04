using MadWizard.Desomnia.Network.Configuration.Services;
using Makaretu.Dns;
using System.Net;

namespace MadWizard.Desomnia.Network
{
    internal static class ServiceNameExt
    {
        extension(ServiceInfo info)
        {
            internal DomainName LocalDomainName => ((IPService)info).ToLocalDomainName(info.ServiceName ?? info.Name.ToLower());
        }

        extension(IPService service)
        {
            internal DomainName ToLocalDomainName(string name) => new($"_{name}", $"_{service.Protocol.ToString().ToLower()}", "local");
        }
    }
}
