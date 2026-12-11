using Opc.Ua;
using Opc.Ua.Configuration;

namespace Mes.Equipment.OpcUa;

/// <summary>OPC UA 애플리케이션 설정(코드로 구성 — XML 설정 파일 없음). 데모용: 보안 정책 None + 익명.</summary>
public static class OpcUaApp
{
    public static async Task<ApplicationInstance> CreateAsync(string name, ApplicationType type, string pkiRoot, int? serverPort = null)
    {
        var cfg = new ApplicationConfiguration
        {
            ApplicationName = name,
            ApplicationUri = $"urn:mes-battery:{name.Replace(' ', '-')}",
            ApplicationType = type,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pkiRoot, "own"),
                    SubjectName = $"CN={name}, O=MES Battery Formation (personal project)",
                },
                TrustedIssuerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pkiRoot, "issuer") },
                TrustedPeerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pkiRoot, "trusted") },
                RejectedCertificateStore = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pkiRoot, "rejected") },
                AutoAcceptUntrustedCertificates = true,
                AddAppCertToTrustedStore = true,
                RejectSHA1SignedCertificates = false,
                MinimumCertificateKeySize = 1024,
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = 15000, MaxMessageSize = 4 * 1024 * 1024 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 },
            TraceConfiguration = new TraceConfiguration(),
        };
        if (type == ApplicationType.Server)
        {
            cfg.ServerConfiguration = new ServerConfiguration
            {
                BaseAddresses = { $"opc.tcp://localhost:{serverPort ?? 4840}/mes" },
                SecurityPolicies = { new ServerSecurityPolicy { SecurityMode = MessageSecurityMode.None, SecurityPolicyUri = SecurityPolicies.None } },
                UserTokenPolicies = { new UserTokenPolicy(UserTokenType.Anonymous) },
                MaxSessionCount = 50,
                MinRequestThreadCount = 2,
                MaxRequestThreadCount = 20,
                MaxQueuedRequestCount = 200,
            };
        }
        await cfg.Validate(type);
        cfg.CertificateValidator.CertificateValidation += (_, e) => e.Accept = true;
        var app = new ApplicationInstance { ApplicationName = name, ApplicationType = type, ApplicationConfiguration = cfg };
        await app.CheckApplicationInstanceCertificate(false, 2048);
        return app;
    }
}
