"""Mock OpenAI-compatible server for 阅微's --aitest diagnostics.
Behaviour is selected by the *model* name in the request body.
"""
import json, time, threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = 18765

_reasoning_once_calls = 0
_reasoning_once_lock = threading.Lock()

def reply(handler, status, payload):
    body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    handler.send_response(status)
    handler.send_header("Content-Type", "application/json; charset=utf-8")
    handler.send_header("Content-Length", str(len(body)))
    handler.end_headers()
    handler.wfile.write(body)

class H(BaseHTTPRequestHandler):
    def log_message(self, *a):  # quiet
        pass

    def do_POST(self):
        n = int(self.headers.get("Content-Length", 0))
        raw = self.rfile.read(n) if n else b"{}"
        try:
            req = json.loads(raw.decode("utf-8"))
        except Exception:
            req = {}
        model = str(req.get("model", ""))

        if model == "401":
            return reply(self, 401, {"error": {"message": "Invalid API key provided: sk-xxx"}})
        if model == "404":
            return reply(self, 404, {"error": {"message": "Not found: /chat/completions"}})
        if model == "429":
            return reply(self, 429, {"error": {"message": "Rate limit exceeded, retry later"}})
        if model == "400":
            return reply(self, 400, {"error": {"message": "model not found"}})
        if model == "trunc":
            return reply(self, 200, {"choices": [{
                "message": {"role": "assistant", "content": ""},
                "finish_reason": "length"}]})
        if model == "empty":
            return reply(self, 200, {"choices": [{
                "message": {"role": "assistant", "content": ""},
                "finish_reason": "stop"}]})
        if model == "array":
            return reply(self, 200, {"choices": [{
                "message": {"role": "assistant", "content": [
                    {"type": "text", "text": "阵"}, {"type": "text", "text": "列可用"}]},
                "finish_reason": "stop"}]})
        if model == "reasoning":
            return reply(self, 200, {"choices": [{
                "message": {"role": "assistant", "content": "", "reasoning_content": "思考后结论：可用"},
                "finish_reason": "stop"}]})
        if model == "reasoning-once":
            # first answer: reasoning only (content=""), retry: a proper answer.
            # Verifies AiService.ChatAsync's single automatic retry (v1.1.2).
            global _reasoning_once_calls
            with _reasoning_once_lock:
                _reasoning_once_calls += 1
                first = _reasoning_once_calls == 1
            if first:
                return reply(self, 200, {"choices": [{
                    "message": {"role": "assistant", "content": "",
                                "reasoning_content": "我需要先想一想……（第一次只给推理）"},
                    "finish_reason": "stop"}]})
            return reply(self, 200, {"choices": [{
                "message": {"role": "assistant", "content": "重试后可用"},
                "finish_reason": "stop"}]})
        if model == "delay":
            time.sleep(2)
        return reply(self, 200, {"choices": [{
            "message": {"role": "assistant", "content": "可用"},
            "finish_reason": "stop"}], "usage": {"prompt_tokens": 12, "completion_tokens": 3}})

    def do_GET(self):
        reply(self, 200, {"ok": True})

if __name__ == "__main__":
    srv = ThreadingHTTPServer(("127.0.0.1", PORT), H)
    print(f"mock server on {PORT}", flush=True)
    srv.serve_forever()
