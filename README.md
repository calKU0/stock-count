# Stock Count

A mobile-first web app for stock counting in a warehouse, integrated with the Comarch ERP XL system.
It replaces an older Windows Forms desktop app and runs on handheld barcode terminals, phones and desktops.
It installs as a full-screen PWA, so on a terminal it looks and feels like a native app.

The UI is in Polish because it is used by Polish warehouse staff. Code and docs are in English.

## Screenshots

Shown with sample data.

| Login | Count list | Scanning |
|:---:|:---:|:---:|
| <img src="docs/screenshots/1-login.png" width="260" alt="Login screen"> | <img src="docs/screenshots/2-readings.png" width="260" alt="List of counts to do"> | <img src="docs/screenshots/3-scan.png" width="260" alt="Scanning screen with recently saved items"> |
| **Quantity** | **Confirmation** | **Preview** |
| <img src="docs/screenshots/4-quantity.png" width="260" alt="Quantity entry after scanning a package barcode"> | <img src="docs/screenshots/5-confirm.png" width="260" alt="Confirmation of an unusual quantity"> | <img src="docs/screenshots/6-preview.png" width="260" alt="Preview of all items in the count"> |

## Features

- **Background barcode scanning.** There is no scan field. The page listens for keystrokes from a keyboard-wedge scanner and tells a scan apart from human typing by timing. A code is caught no matter which element has focus, and anything the scanner typed into a field is removed again.
- **Blind counting.** Operators never see the expected stock. The server compares the counted quantity with stock and asks for confirmation only when the number looks wrong. Neither the stock level nor the threshold is sent to the browser.
- **Fast, keyboard-only flow.** Scan, type the quantity, press Enter. Esc and the arrow keys work everywhere, so terminals with hardware keypads need no touch at all.
- **Badge login.** Operators log in by scanning a badge or by typing their acronym and password. Credentials are checked against the operator table `dbo.KontrolaPakowaniaOperatorzy` in the ERP database; the app does not log in to the ERP for each operator.
- **Packaging awareness.** When a package barcode is scanned, the app shows the unit conversion so the quantity is entered in the right unit.
- **Item preview** with search, filters and delete, plus a per-device "recently saved" list.
- **Responsive layout** tuned for small, low-resolution terminal screens, including landscape mode, with large touch targets.
- **Offline screen** and instant start-up through a service worker.

## Tech stack

- ASP.NET Core 10: Razor Pages and minimal APIs
- Dapper with SQL Server
- Comarch ERP XL API (a 32-bit native library, so the app runs as x86)
- Vanilla JavaScript (ES2017, for older Android WebViews) and plain CSS, with no front-end build step
- PWA: web app manifest and service worker
- Hosted on IIS, or as a Windows service

## Architecture notes

- **One shared ERP session.** The ERP API is not thread-safe and logging in is slow. The app keeps one service session behind a lock and logs in again only when the session drops.
- **Cached document handles.** A count document stays open in the ERP while it is being used and closes after a short idle time. The first save takes about 2 s; later saves are well under a second.
- **Password check in a child process.** Checking a password means logging in to the ERP, and that would disturb the shared session. Instead, the app starts a short-lived copy of itself, passes the credentials over stdin, and kills it if it hangs. Only a few checks can run at the same time.
- **Reads and writes are split.** All reads are plain SQL through Dapper. All writes go through the official ERP API, so the ERP's business rules stay in force.
- **Server-side validation.** Quantity parsing, warehouse checks and access checks run on the server. The client only handles the interface.

## Project structure

```
StockCount.Web/
  Infrastructure/   ERP session, SQL repository, API endpoints, options
  Pages/            Razor Pages (login, count list, counting screen)
  wwwroot/          CSS, JavaScript, service worker, manifest, icons
  Lib/              ERP API wrapper assembly (not included: it ships with Comarch ERP XL)
docs/screenshots/   Screenshots used in this README
```
