# Deployment on the company LAN

## A. Prepare the Main Computer (once)

1. **Choose the Main Computer:** the most reliable PC. It should stay on during working hours, sit on a UPS, and have a
   **fixed IP address** (set a DHCP reservation in the router, e.g. `192.168.1.10`). Disable sleep:
   *Settings → System → Power → Sleep: Never*.
2. **Network profile:** *Settings → Network → Properties → **Private network***. The API firewall rule only applies to Private/Domain networks.
3. **MySQL 9.7** is installed. Apply the settings in `deploy/mysql/mysql-server-recommended.ini`
   (especially `bind-address=127.0.0.1`) and restart the MySQL service.
4. Build the packages on the development PC: `.\deploy\publish.ps1`. This produces `artifacts\api` and `artifacts\desktop`.
5. Copy the repository's `deploy` folder and `artifacts\api` to the Main Computer. Then, in **PowerShell as administrator**:
   ```powershell
   .\deploy\mysql\setup-database.ps1 -Environment Production
   .\deploy\main-computer\install-api.ps1 -PublishDirectory .\artifacts\api
   ```
   The script prints the **client address** (e.g. `https://MAIN-PC:5443/`) and the **certificate thumbprint**.
6. Get the first administrator password from `C:\MedicalTrading\Logs\Api\api-*.log` (search for `FIRST RUN`).
   Sign in and change it immediately.

## B. Install a client PC

1. Copy `artifacts\desktop` to e.g. `C:\Program Files\MedicalTrading`. Create a desktop shortcut to `MedicalTrading.Desktop.exe`.
   No .NET installation is needed: the package is self-contained.
2. Edit `appsettings.json` next to the exe: set `ApiBaseUrl` and `CertificateThumbprint`.
   Alternatively, enter them in the app: **Sign-in screen → Server settings → Test connection → Save**.
3. Test: the Server settings screen should say *Connected … Database: online*.

## C. Upgrading

Publish again, then re-run `install-api.ps1` on the Main Computer. It **backs up the database first**, replaces the program
files, keeps configuration and certificate, and restarts. Migrations run automatically. Then copy the new
`artifacts\desktop` to each client.

## D. Troubleshooting

| Symptom | Check |
|---|---|
| Client: "Cannot reach the server" | Main Computer on? Same network? `Test-NetConnection MAIN-PC -Port 5443` from the client. Firewall rule exists? Network profile Private? |
| Status bar red, but the server is reachable | Database offline: `Get-Service MySQL97` on the Main Computer. |
| HTTPS certificate error | The thumbprint in client settings must match `C:\MedicalTrading\Api\certs\thumbprint.txt`. |
| Service won't start | `C:\MedicalTrading\Logs\Api\` and Windows Event Viewer → Application. |
