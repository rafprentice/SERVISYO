# SERVISYO

A Cebu-based service-provider booking platform. Customers find and book local service providers (plumbing,
cleaning, repairs ...); providers manage their services, schedule and bookings; administrators approve providers,
moderate reviews and watch the platform.

**Stack:** ASP.NET Core MVC (C#, .NET 10) · Entity Framework Core 10 · Microsoft SQL Server (LocalDB) · Razor views,
HTML, CSS, JavaScript · xUnit tests.

## 1. What you need

| Tool | Version | Check |
|---|---|---|
| .NET SDK | 10.0 | `dotnet --version` shows `10.x` |
| SQL Server LocalDB | any recent (comes with Visual Studio's "ASP.NET and web development" workload, or the SQL Server Express installer) | `sqllocaldb info` lists `MSSQLLocalDB` |
| EF Core command-line tool | 10.x | `dotnet ef --version` |

Install the EF Core tool once if it is missing:

```powershell
dotnet tool install --global dotnet-ef
```

## 2. Get the code

```powershell
git clone https://github.com/rafprentice/servisyo.git
cd servisyo
```

(Or extract the submitted zip and open a terminal in the extracted folder.)

## 3. Create the database

The connection string is in `src/Servisyo.Web/appsettings.Development.json` and points to LocalDB:
`Server=(localdb)\MSSQLLocalDB;Database=SERVISYO;Trusted_Connection=True`.
This command creates the `SERVISYO` database with every table, CHECK rule, function, view, stored procedure and
trigger (all EF Core migrations, up to database v2.17):

```powershell
dotnet ef database update --project src/Servisyo.Web
```

## 4. Build, test and run

```powershell
dotnet build
dotnet test
dotnet run --project src/Servisyo.Web
```

Open **http://localhost:5262** in a browser (the terminal also prints the address). Stop the site with **Ctrl+C**.

On the first run the website creates the service categories and one administrator account:

| Role | Email | Password |
|---|---|---|
| Administrator | `admin@servisyo.com` | `admin123` (development only; change it on a real server) |

Customers and service providers sign up on the site itself (**Register**). A new provider stays *Pending* until the
administrator approves it under **Admin → Providers**. More administrators are added only by a signed-in administrator,
under **Admin → Users → + Register Admin** (there is no public sign-up for administrators).

## 5. Optional settings (not needed to run)

Without them the site still runs: emails (verification and password-reset codes) are **not sent** but written to the
terminal log, so you can copy the code from there.

```powershell
# keep password-reset codes valid across restarts (any random text of 32+ characters)
dotnet user-secrets set "PasswordReset:CodeSecret" "<a long random text>" --project src/Servisyo.Web

# really send emails through Gmail (needs a Google App Password, not your Gmail password)
dotnet user-secrets set "Email:Mode" "Smtp" --project src/Servisyo.Web
dotnet user-secrets set "Email:Username" "<your gmail address>" --project src/Servisyo.Web
dotnet user-secrets set "Email:AppPassword" "<16-character app password>" --project src/Servisyo.Web
```

User-secrets stay on your own computer; they are never part of the repository.

## Project layout

| Folder | What is in it |
|---|---|
| `src/Servisyo.Web` | The website: controllers, services (business rules), models, view models, Razor views, `wwwroot` (CSS / JS), EF Core `Migrations` |
| `tests/Servisyo.Tests` | xUnit tests (`dotnet test`) |
| `docs` | Documentation; `docs/sql/DatabaseDesign-v2.sql` is the full database design (tables, rules, functions, views, procedures, triggers) with a self-test |
| `tools` | PowerShell scripts that install each database update on a developer laptop and prepare the online (MonsterASP) deploy |

## Troubleshooting

- **`dotnet ef` not found:** run `dotnet tool install --global dotnet-ef`, then open a new terminal.
- **Cannot connect to `(localdb)\MSSQLLocalDB`:** run `sqllocaldb start MSSQLLocalDB` (or `sqllocaldb create MSSQLLocalDB` first), then repeat step 3.
- **`dotnet --version` is not 10.x:** install the .NET 10 SDK from https://dotnet.microsoft.com/download.
- **The page says a table or column does not exist:** step 3 was skipped or failed; run it again.

## Running the database self-test (optional)

`docs/sql/DatabaseDesign-v2.sql` ends with a self-test (57 tests, every one rolled back). Run it in SSMS on a
**copy** of the database, after step 3; the Messages tab should say *all 57 tests passed*.
