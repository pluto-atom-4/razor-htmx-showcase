# Deployment notes

These notes cover a local container. There is no hosted deployment, and behaviour behind a proxy is not verified.

## Run the container

Run from the repository root, with `.env` set up as in the README.

1. Start SQL Server: `docker compose up -d --wait sql-server`
2. Create the schema and demo users (see below).
3. Start the app: `docker compose --profile app up -d --build web`
4. Check it: `curl -i http://localhost:8080/health` returns 200 when the database is reachable.
5. Stop: `docker compose --profile app down` removes both containers; the database volume stays.

Set `WEB_PORT` to publish another host port. The port is bound to `127.0.0.1` only.

### Schema and users

The image does not migrate the database. `./scripts/apply-migrations.sh` applies migrations from the host and needs the .NET SDK and `dotnet-ef`.

Migrations create no users. The only built-in way is the development seed, run from the host, which also applies migrations. Stop it with Ctrl+C after it starts listening.

```bash
set -a; . ./.env; set +a
FACTORY_DEV_SEED=true ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 \
  dotnet run --project FactoryApp.Web --no-launch-profile
```

Seeded users share a password that is public in this repository. Use them only on your own machine.

## Configuration and security

- `docker-compose.yml` builds the connection string from `MSSQL_SA_PASSWORD`. The password must not contain `'`.
- The app connects as `sa` and trusts the server certificate. This is for local use only.
- Do not share the output of `docker compose config` or `docker inspect`: both show the password.
- The SQL Server and app ports are published on `127.0.0.1` only.

## HTTP and cookies

The container serves plain HTTP on port 8080. The app runs in Production, so the sign-in cookie is marked `Secure`. Browsers that treat `http://localhost` as secure accept it; on any other host name over HTTP, sign-in will not persist. Put TLS in front for anything but local use.

Cookies are not separated by port, so signing in to `dotnet run` and to the container on `localhost` replaces the other session.

## Limits

- Single instance only: live events are held in memory, and login keys are not shared.
- Login keys are not persisted outside the container. Restarting the same container (`restart`, or `stop` then `start`) keeps users signed in. Recreating it (`up --force-recreate`, `down` then `up`, or a new image) signs users out.
- Over HTTP/1.1 a browser opens about 6 connections per origin, and each open board or build page holds one for `/events`.
- A column refresh can drop a half-filled test-run form.
- A stream that is already open stays open after sign-out in another tab or after the session expires.

## Behind a proxy (not verified)

`/events` sends `Cache-Control: no-cache, no-transform` and `X-Accel-Buffering: no`, and a `ping` on connect and after 15 seconds without another event. nginx directives for streaming:

```nginx
location /events {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Connection "";
    proxy_set_header Host $http_host;
    proxy_buffering off;
    proxy_cache off;
    gzip off;
    proxy_read_timeout 60s;
}
```

`proxy_read_timeout` must stay above 15 seconds. Other locations need the same `Host` header. The app does not read forwarded headers, so behind a TLS proxy its absolute redirects use `http`.

## Check the stream

`scripts/check-sse.sh` waits for a `ping` from the app server. It proves nothing about a proxy.

It reads the cookie from `SSE_COOKIE`. Copy the `factory.auth` value from the browser developer tools after signing in, then in bash:

```bash
read -rs -p 'factory.auth value: ' value; echo
SSE_COOKIE="factory.auth=$value" ./scripts/check-sse.sh http://localhost:8080
unset value
```

Without a browser (bash):

```bash
jar=$(mktemp)
token=$(curl -s -c "$jar" http://localhost:8080/Login |
  sed -n 's/.*name="__RequestVerificationToken"[^>]*value="\([^"]*\)".*/\1/p')
read -r -p 'Email: ' email
read -rs -p 'Password: ' password; echo
export SSE_COOKIE=$(printf '%s' "$password" | curl -s -b "$jar" -D - -o /dev/null \
  --data-urlencode "Email=$email" --data-urlencode 'Password@-' \
  --data-urlencode "__RequestVerificationToken=$token" http://localhost:8080/Login |
  grep -o 'factory\.auth=[^;]*')
unset password
./scripts/check-sse.sh
rm -f "$jar"
unset SSE_COOKIE
```

`SSE_TIMEOUT` sets the wait in seconds (default 10). Exit codes: 0 ping received, 1 no ping, 2 usage or setup error.
