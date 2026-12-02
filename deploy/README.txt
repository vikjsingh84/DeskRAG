DeskRAG - uCollect support assistant
====================================

This folder is the whole application. It needs no .NET, Node.js or other runtime on the server.

  DeskRAG.exe / DeskRAG   the server, with the web UI built in
  appsettings.json        settings
  data/deskrag.db         knowledge base (93 uCollect help-center articles), sessions and audit log

  embedding-server/       local embeddings server (llama-server with the Qwen3-Embedding-0.6B model), Windows

DeskRAG starts the embeddings server itself and runs it on 127.0.0.1:8090. It starts and stops with
DeskRAG; nothing else needs to be installed. Keep the embedding-server folder next to DeskRAG.exe.

Keep data/ when you upgrade: replace only the executable (and merge any new settings).


1. Configure
------------
Edit appsettings.json:

  Urls                     address and port to listen on (default http://0.0.0.0:5080)
  AiProviders:ChatMode     which chat endpoint answers: "frontier" or "private" (empty: Frontier if fully set)
  AiProviders:Frontier     cloud OpenAI-compatible endpoint: BaseUrl (ending in /v1), ApiKey, Model
  AiProviders:Private      local OpenAI-compatible endpoint: BaseUrl, Model
  AiProviders:Embeddings   leave empty to use the built-in embeddings server (Windows), or set BaseUrl and
                           Model of your own OpenAI-compatible /v1/embeddings endpoint
  EmbeddingServer          the built-in embeddings server: Enabled, Port, Arguments. Set Enabled to false on
                           Linux or when you use your own embeddings endpoint.
  Auth:Users               staff accounts (see 3.)

The articles are embedded in the background as soon as the Embeddings endpoint is reachable, and again
automatically whenever you change the embeddings model. Progress shows in the log.
After switching embeddings models, check Rag:MinSimilarityScore (default 0.35) with a few real questions.

Secrets can be passed as environment variables instead of being written in the file, using "__"
between levels, for example:  AiProviders__Frontier__ApiKey=...


2. Run
------
Windows:   DeskRAG.exe
Linux:     chmod +x DeskRAG && ./DeskRAG

Open http://<server>:5080. Health check: http://<server>:5080/api/health/ready

To use another port without editing the file:   DeskRAG --urls http://0.0.0.0:8080


3. Staff accounts
-----------------
Customers chat without signing in. Staff sign in to add and approve pages and handle escalations.

  DeskRAG.exe hash-password "<password>"        (Linux: ./DeskRAG hash-password "<password>")

Put the printed hash in appsettings.json:

  "Users": [
    { "Username": "agent", "DisplayName": "Support Agent", "Role": "support_agent", "PasswordHash": "<hash>" }
  ]

Roles: support_agent, hr_admin. For a private demo only, "DemoLogin": true enables one-click role
switching without passwords. Never enable it on a server reachable by others.


4. Run as a service
-------------------
Windows (elevated prompt; the service runs from this folder):

  sc.exe create DeskRAG binPath= "C:\DeskRAG\DeskRAG.exe" start= delayed-auto
  sc.exe start DeskRAG

  Logs go to the Windows Event Log (Application, source DeskRAG).

Linux (systemd), with the folder at /opt/deskrag:

  sudo useradd --system --home-dir /opt/deskrag --shell /usr/sbin/nologin deskrag
  sudo chown -R deskrag:deskrag /opt/deskrag
  sudo chmod +x /opt/deskrag/DeskRAG

  /etc/systemd/system/deskrag.service:

    [Unit]
    Description=DeskRAG support assistant
    After=network-online.target
    Wants=network-online.target

    [Service]
    Type=notify
    User=deskrag
    WorkingDirectory=/opt/deskrag
    ExecStart=/opt/deskrag/DeskRAG
    Environment=DOTNET_BUNDLE_EXTRACT_BASE_DIR=/opt/deskrag/data/.cache
    Restart=on-failure

    [Install]
    WantedBy=multi-user.target

  sudo systemctl daemon-reload && sudo systemctl enable --now deskrag
  journalctl -u deskrag -f


  The embeddings server is stopped together with the service.


5. Adding pages
---------------
Paste the address of a web page into "Add a page from a URL" in the sidebar. The page is read, split into
sections at its headings and searchable within seconds. Adding a URL that is already in the knowledge base
updates it (staff only). Pages added by customers wait for a staff member to approve them.

The server must be able to reach the page. Only public addresses are fetched; set
Rag:AllowPrivateNetworkUrls to true to add pages from an intranet. Pages that need a sign-in or build their
content with JavaScript cannot be added.


6. HTTPS and reverse proxies
----------------------------
Put the app behind your usual web server or load balancer for TLS (IIS with URL Rewrite + ARR,
nginx, or similar), forwarding to http://127.0.0.1:5080, and set Hosting:TrustForwardedHeaders to true.
Streaming answers need response buffering turned off for the proxied path.


7. Backups
----------
Stop the service and copy the data/ folder. It holds the database and the token signing key.
