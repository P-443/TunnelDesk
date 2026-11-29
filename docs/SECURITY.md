# Security boundaries

TunnelDesk is a tunneling tool, not a WFP bypass, firewall bypass, ICS controller, VPN driver, or general SSH server.

## Defaults

- The default bind address is `127.0.0.1`.
- Passwords are generated per UI start and are not persisted.
- Logs omit password and private-key material.
- Non-loopback exposure requires an explicit UI selection and operator-managed firewall policy.

## Host key and settings

The app layer generates an RSA-3072 host key once and stores PKCS#8 bytes under the current user's local application-data directory. On Windows it attempts current-user DPAPI protection without adding a package dependency; on non-Windows build hosts the same code remains buildable. Corruption is surfaced as an explicit recovery error so replacement is intentional.

Only non-secret settings are saved as JSON: bind address, port, and optional outbound source address.

## Limits and unsupported features

TunnelDesk advertises a narrow algorithm and feature set in code documentation: ECDH P-256, RSA-SHA2-256, AES-256-CTR, HMAC-SHA2-256, and no compression. This repository's package-free integration harness validates the implemented bounded transport surface; internet-facing production use should add broader interoperability and hostile-input review.

Shell, exec, PTY, SFTP, agent forwarding, and subsystems are unsupported.
