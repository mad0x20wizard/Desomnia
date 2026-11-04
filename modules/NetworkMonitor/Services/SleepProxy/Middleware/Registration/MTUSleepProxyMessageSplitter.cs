using Autofac;
using Autofac.Core.Resolving.Pipeline;
using MadWizard.Desomnia.Network.Naming.Options;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Makaretu.Dns;

namespace MadWizard.Desomnia.Network.SleepProxy.Middleware.Registration
{
    public sealed class MTUSleepProxyMessageSplitter : IResolveMiddleware
    {
        public PipelinePhase Phase => PipelinePhase.ParameterSelection;

        public void Execute(ResolveRequestContext context, Action<ResolveRequestContext> next)
        {
            if (context.FirstParameterOfType<SleepProxyRegistration>() is SleepProxyRegistration registration)
            {
                ushort mtu = context.FirstParameterOfType<ushort>();
                var proxy = context.FirstParameterOfType<SleepProxyService>() ?? throw new InvalidOperationException("A destination Sleep Proxy is required.");
                var update = SleepProxyRegistrationFormat.BuildUpdateMessage(registration, proxy, context.Resolve<SleepProxyExtensionRegistry>());

                context.ChangeParameters([TypedParameter.From(Split(update, mtu == 0 ? null : mtu))]);
            }

            next(context);
        }

        // A zero MTU explicitly permits IP fragmentation. No EDNS option is ever split into bytes.
        internal static Message[] Split(Message update, ushort? mtu)
        {
            if (mtu == null)
            {
                if (update.ToByteArray().Length > SleepProxyProtocolLimits.MaximumDatagramBytes)
                    throw new NotSupportedException("Registration exceeds the UDP datagram limit.");

                return [update];
            }

            var paging = update.Options.OfType<EdnsPagingOption>().SingleOrDefault();

            var common = update.Options.Where(option => option is EdnsOwnerOption or EdnsLeaseOption).ToArray();
            var groups = Group(update).ToArray();
            List<Message> pages = [];
            var current = NewPage();

            foreach (var (record, option) in groups)
            {
                Add(current, record, option);

                if (current.ToByteArray().Length > mtu)
                {
                    Remove(current, record, option);

                    if (current.AuthorityRecords.Count > 0 || current.Options.Any(o => o is not EdnsOwnerOption and not EdnsLeaseOption and not EdnsPagingOption))
                        pages.Add(current);

                    current = NewPage();
                    Add(current, record, option);

                    if (current.ToByteArray().Length > mtu)
                        throw new NotSupportedException("A registration record exceeds the packet budget. Increase MTU or explicitly allow IP fragmentation (MTU 0).");
                }
            }

            pages.Add(current);

            if (pages.Count > 1 && paging == null && update.Options.OfType<EdnsExtensibleOption>().Any())
                throw new NotSupportedException("The proxy does not advertise paging and this registration exceeds the packet budget.");

            if (pages.Sum(page => page.ToByteArray().Length) > SleepProxyProtocolLimits.MaximumRegistrationBytes)
                throw new NotSupportedException("Registration exceeds the buffered byte limit.");

            if (pages.Count > SleepProxyProtocolLimits.MaximumPages)
                throw new NotSupportedException("Registration exceeds the page limit (1024).");

            for (int index = 0; index < pages.Count; index++)
                foreach (var frame in pages[index].Options.OfType<EdnsPagingOption>())
                {
                    frame.Index = (ushort)(index + 1);
                    frame.Count = (ushort)pages.Count;
                }

            return [.. pages];

            Message NewPage()
            {
                var message = new Message { Id = update.Id, Opcode = update.Opcode };

                message.Questions.AddRange(update.Questions);

                var opt = new OPTRecord { Options = [.. common] };

                if (paging != null)
                    opt.Options.Add(new EdnsPagingOption
                    {
                        RegistrationId = paging.RegistrationId,
                        Version = paging.Version,
                        FrameworkVersion = paging.FrameworkVersion
                    });

                message.AdditionalRecords.Add(opt);

                return message;
            }
        }

        private static IEnumerable<(ResourceRecord? Record, EdnsOption? Option)> Group(Message message)
        {
            foreach (var record in message.AuthorityRecords)
                yield return (record, null);

            foreach (var option in message.Options.Where(option => option is not EdnsOwnerOption and not EdnsLeaseOption and not EdnsPagingOption))
                yield return (null, option);
        }

        private static void Add(Message message, ResourceRecord? record, EdnsOption? option)
        {
            if (record != null)
                message.AuthorityRecords.Add(record);

            if (option != null)
                message.AdditionalRecords.OfType<OPTRecord>().Single().Options.Add(option);
        }

        private static void Remove(Message message, ResourceRecord? record, EdnsOption? option)
        {
            if (record != null)
                message.AuthorityRecords.Remove(record);

            if (option != null)
                message.AdditionalRecords.OfType<OPTRecord>().Single().Options.Remove(option);
        }
    }
}
