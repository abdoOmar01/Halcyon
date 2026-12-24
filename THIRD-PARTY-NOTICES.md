# Third-party notices

Halcyon is licensed under the Mozilla Public License 2.0 (see `LICENSE`). It uses the
components below, under their own licences.

## Bundled with Halcyon

| Component | Used for | Licence |
|---|---|---|
| [Readability.js](https://github.com/mozilla/readability) (Mozilla; `Pages/vendor`) | Reader view | Apache-2.0, full text in `src/Halcyon.App/Pages/vendor/Readability-LICENSE.md` |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | View models | MIT, (c) .NET Foundation and Contributors |
| [Velopack](https://github.com/velopack/velopack) | Installer and updates | MIT, (c) 2021 Caelan Sayler, (c) 2024 Velopack Ltd. |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | History, bookmarks, downloads | MIT, (c) Microsoft Corporation |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | SQLite bindings | Apache-2.0, (c) SourceGear, LLC |
| [SQLite](https://sqlite.org/copyright.html) | Database engine | Public domain |
| [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) SDK | Hosting the web engine | Microsoft's BSD-style licence, reproduced below |

The web engine itself is the **Microsoft Edge WebView2 Runtime**, which is part of Windows (or
installed by Microsoft's own installer). It isn't distributed with Halcyon and is covered by
Microsoft's own licence terms.

## Downloaded at run time

| Component | Used for | Licence |
|---|---|---|
| [EasyList and EasyPrivacy](https://easylist.to/) by The EasyList authors | Ad and tracker blocking, fetched from easylist.to and refreshed weekly | GPL-3.0 or CC BY-SA 3.0+, at your choice |

`src/Halcyon.App/Filters/starter.txt` is Halcyon's own short list of well-known ad and tracker
hosts, used only until EasyList has downloaded.

Halcyon's icons, sounds and themes are its own work, under the MPL-2.0 like the rest of Halcyon.

## MIT licence

For CommunityToolkit.Mvvm, Microsoft.Data.Sqlite and Velopack, each with its copyright line above:

```
Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN
NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Microsoft.Web.WebView2 SDK licence

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
