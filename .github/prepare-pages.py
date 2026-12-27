"""Set public configuration and SPA fallback in the published Pages artifact."""
import json
import os
from pathlib import Path
import re
import shutil
import sys
from urllib.parse import urlsplit

root = Path(sys.argv[1])
api_url = os.environ.get("API_BASE_URL", "")
base_path = os.environ.get("PAGES_BASE_PATH", "")
api = urlsplit(api_url)
if api.scheme != "https" or not api.hostname or api.username or api.password or api.query or api.fragment or not api.path.endswith("/api/"):
    sys.exit("API_BASE_URL must be an HTTPS URL ending in /api/ with no credentials, query or fragment")
if not re.fullmatch(r"/(?:[A-Za-z0-9._~-]+/)*", base_path):
    sys.exit("PAGES_BASE_PATH must start and end with /, for example /actynote/ or /")
config_path = root / "appsettings.json"
config = json.loads(config_path.read_text())
config["ApiBaseUrl"] = api_url
config_path.write_text(json.dumps(config, indent=2) + "\n")
index_path = root / "index.html"
index = index_path.read_text()
if index.count('<base href="/" />') != 1:
    sys.exit("Could not find the expected base element in index.html")
index_path.write_text(index.replace('<base href="/" />', f'<base href="{base_path}" />'))
shutil.copyfile(index_path, root / "404.html")
(root / ".nojekyll").touch()
