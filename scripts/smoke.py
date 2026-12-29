"""Run the actual HTTP server with synthetic events; no external network."""
import json, os, pathlib, socket, subprocess, tempfile, time, urllib.request, urllib.error

root = pathlib.Path(__file__).resolve().parents[1]
dll = root / "src/RelayGuard/bin/Release/net10.0/RelayGuard.dll"
with socket.socket() as s:
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
base = f"http://127.0.0.1:{port}"
key = "local-test-api-key-keep-private"
signing = "different-local-test-signing-key"
with tempfile.TemporaryDirectory() as temp:
    env = os.environ.copy()
    env.update({"ASPNETCORE_URLS": base, "Relay__ApiKey": key, "Relay__SigningKey": signing,
                "Relay__StorePath": str(pathlib.Path(temp)/"queue.json"), "Relay__Target": base + "/demo/receiver",
                "Relay__DemoReceiver": "true", "Relay__BaseDelaySeconds": "0.1", "Relay__MaxAttempts": "3"})
    log = open(pathlib.Path(temp)/"server.log", "w+")
    def start():
        return subprocess.Popen(["dotnet",str(dll)],env=env,cwd=root/"src/RelayGuard",stdout=log,stderr=subprocess.STDOUT)
    def stop(proc):
        proc.terminate()
        try: proc.wait(timeout=10)
        except subprocess.TimeoutExpired: proc.kill(); proc.wait()
    def request(path, method="GET", payload=None, auth=True, idem=None):
        h = {}
        if auth: h["X-Api-Key"] = key
        if idem: h["Idempotency-Key"] = idem
        data = None
        if payload is not None:
            data = json.dumps(payload).encode()
            h["Content-Type"] = "application/json"
        req = urllib.request.Request(base + path, data=data, headers=h, method=method)
        try:
            with urllib.request.urlopen(req, timeout=3) as r:
                body = r.read()
                return r.status, json.loads(body) if body else None
        except urllib.error.HTTPError as e:
            return e.code, None
    def ready():
        for _ in range(80):
            try:
                if request("/health",auth=False)[0] == 200: return
            except (OSError,urllib.error.URLError): pass
            time.sleep(.1)
        raise RuntimeError("server failed to start")
    def wait_status(id, expected):
        for _ in range(80):
            code, value = request("/api/events/"+id)
            if code == 200 and value["status"] == expected: return value
            time.sleep(.1)
        raise RuntimeError(f"event {id} did not reach {expected}")
    p = start()
    try:
        ready()
        assert b"Delivery overview" in urllib.request.urlopen(base+"/",timeout=3).read()
        assert b"/api/events" in urllib.request.urlopen(base+"/dashboard.js",timeout=3).read()
        print("PASS: dashboard HTML and JavaScript served by the API")
        assert request("/api/events",auth=False)[0] == 401
        event = {"type":"order.created","payload":{"orderId":"DEMO-001","failUntilAttempt":2}}
        code, submitted = request("/api/events","POST",event,idem="demo-one")
        assert code == 202
        id = submitted["id"]
        code, duplicate = request("/api/events","POST",event,idem="demo-one")
        assert code == 200 and duplicate["id"] == id
        conflicting = {"type":"order.created","payload":{"orderId":"DEMO-002"}}
        assert request("/api/events","POST",conflicting,idem="demo-one")[0] == 409
        delivered = wait_status(id,"Delivered")
        assert delivered["attempts"] == 3 and delivered["lastStatus"] == 200
        code, failed = request("/api/events","POST",
            {"type":"order.created","payload":{"failUntilAttempt":99}},idem="demo-fail")
        assert code == 202
        dead = wait_status(failed["id"],"DeadLetter")
        assert dead["attempts"] == 3 and dead["lastStatus"] == 503
        print("PASS: HTTP auth, acceptance, duplicate/conflicting keys, signed retry, dead-letter")
        stop(p)
        p = start()
        ready()
        assert request("/api/events/"+id)[1]["status"] == "Delivered"
        assert request("/api/events/"+failed["id"])[1]["status"] == "DeadLetter"
        print("PASS: terminal statuses persist after process restart")
    except Exception:
        log.flush(); log.seek(0); print(log.read()); raise
    finally:
        if p.poll() is None: stop(p)
        log.close()
