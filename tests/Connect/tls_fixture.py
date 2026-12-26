"""Private temporary PKI owned by this test process. No system certificate enrollment."""
from contextlib import contextmanager
import json
from pathlib import Path
import secrets
import ssl
import subprocess
import tempfile

FIXTURE_DLL = Path(__file__).resolve().parent / "CertificateFixture/bin/Release/net10.0/Nexora.Connect.CertificateFixture.dll"

@contextmanager
def fixtures(dotnet, variant="valid"):
    with tempfile.TemporaryDirectory(prefix="nexora-connect-tls-") as tmp:
        root=Path(tmp)
        password=secrets.token_urlsafe(48)
        done=subprocess.run([dotnet, str(FIXTURE_DLL), str(root), variant], input=password+"\n", text=True, capture_output=True, timeout=30)
        if done.returncode!=0: raise RuntimeError("Synthetic certificate preparation failed")
        pins=json.loads(done.stdout)
        yield {"base":root,"password":password,"ca":root/"root.pem","leaf":root/"leaf.pfx",**pins}

def args(dotnet,dll,fixture,stdin=True):
    return [dotnet,dll,"--tls-loopback",str(fixture["leaf"]),str(fixture["ca"]),fixture["leafPin"],fixture["caPin"]]+(["--synthetic-fixture-stdin"] if stdin else [])

def context(fixture):
    c=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT);c.load_verify_locations(cafile=str(fixture["ca"]))
    return c
