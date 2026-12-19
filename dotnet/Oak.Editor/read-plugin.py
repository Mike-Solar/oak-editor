"""Independent OPP/1 peer. Run only with the temporary smoke-test manifest."""
import json
import os
import pathlib
import sys


def call(key, method, params):
    print(json.dumps(dict(jsonrpc="2.0", id=key, method=method, params=params)), flush=True)
    answer = json.loads(input())
    assert answer["id"] == key, answer
    return answer


assert "OAK_LINKED_MEDIA" not in os.environ
again = pathlib.Path("again")
caps = ["project.read"] if again.exists() else ["project.read", "timeline.read", "media.read"]
hello = call("hello", "session.hello", dict(api=1, name="test", version="1",
                                            capabilities=caps + ["timeline.edit"]))
assert hello["result"]["granted"] == caps
project = call(2, "project.get_info", {})["result"]
assert project["modified"] and project["path"] is None
seq, = project["sequences"]
assert seq["width"] == 640 and seq["height"] == 360
assert seq["fps"] == {"num": 30, "den": 1}
assert seq["duration"] == {"num": 1, "den": 1}
if not again.exists():
    item, = call(3, "media.list_footage", {})["result"]["footage"]
    assert item["name"] == "tone.mkv"
    assert call(4, "timeline.get_structure", {})["error"]["code"] == -32602
    error = call(5, "timeline.get_structure", {"sequence": "missing"})["error"]
    assert error["code"] == -32003 and error["data"]["entity"] == "missing"
    data = call("查询", "timeline.get_structure", {"sequence": seq["id"]})["result"]["sequence"]
    assert data["id"] == seq["id"] and item["path"] not in json.dumps(data)
    tracks = {t["type"]: t for t in data["tracks"] if t["clips"]}
    for kind in ["audio", "video"]:
        clip, = tracks[kind]["clips"]
        assert clip["footage"] == item["id"] and clip["enabled"], clip
        assert clip["in"] == clip["media_in"] == {"num": 0, "den": 1}
        assert clip["out"] == seq["duration"]
    again.touch()
    sys.exit(1)

assert call(3, "media.list_footage", {})["error"]["code"] == -32000
assert call(4, "timeline.get_structure", {"sequence": seq["id"]})["error"]["code"] == -32000
event = "timeline.structure_changed"
error = call(5, "events.subscribe", {"events": [event]})["error"]
assert error["code"] == -32000 and error["data"]["event"] == event
for line in sys.stdin:
    msg = json.loads(line)
    if msg["method"] == "session.shutdown":
        pathlib.Path("queried.stopped").touch()
        break
    assert msg["method"] == "session.ping"
    print(json.dumps(dict(jsonrpc="2.0", id=msg["id"], result={})), flush=True)
    pathlib.Path("queried").touch()
