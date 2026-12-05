// Cloudflare Worker for tg-ws-proxy (Flowseal), based on docs/RU/CfWorker.md.
// Change against upstream: dst is restricted to Telegram hosts and subnets,
// so the public worker address cannot be used as a relay to arbitrary sites.
import { connect } from "cloudflare:sockets";

// Official Telegram IPv4 subnets (core.telegram.org/resources/cidr.txt).
const TG_NETS = [
	"91.108.56.0/22", "91.108.4.0/22", "91.108.8.0/22", "91.108.16.0/22",
	"91.108.12.0/22", "149.154.160.0/20", "91.105.192.0/23", "91.108.20.0/22",
	"185.76.151.0/24",
];

function ipv4ToInt(ip) {
	const p = ip.split(".");
	if (p.length !== 4) return null;
	let n = 0;
	for (const s of p) {
		if (!/^\d{1,3}$/.test(s)) return null;
		const v = Number(s);
		if (v > 255) return null;
		n = n * 256 + v;
	}
	return n;
}

function inTelegramNets(ip) {
	const n = ipv4ToInt(ip);
	if (n === null) return false;
	return TG_NETS.some((cidr) => {
		const [base, bits] = cidr.split("/");
		const size = 2 ** (32 - Number(bits));
		const start = ipv4ToInt(base);
		return n >= start && n < start + size;
	});
}

function allowedDst(dst) {
	if (!dst) return false;
	const h = dst.toLowerCase();
	const names = ["telegram.org", "t.me", "telegram.me", "telesco.pe"];
	for (let i = 0; i < names.length; i++) {
		if (h === names[i] || h.endsWith("." + names[i])) return true;
	}
	return inTelegramNets(h);
}

function toBytes(data) {
	if (data instanceof ArrayBuffer) {
		return new Uint8Array(data);
	}
	if (typeof data === "string") {
		return new TextEncoder().encode(data);
	}
	if (data && typeof data.arrayBuffer === "function") {
		return data.arrayBuffer().then((ab) => new Uint8Array(ab));
	}
	return new Uint8Array();
}

export default {
	async fetch(request) {
		if ((request.headers.get("Upgrade") || "").toLowerCase() !== "websocket") {
			return new Response("Expected websocket", { status: 426 });
		}

		const url = new URL(request.url);
		if (url.pathname !== "/apiws") {
			return new Response("Not found", { status: 404 });
		}

		const dst = url.searchParams.get("dst");
		if (!allowedDst(dst)) {
			return new Response("Forbidden", { status: 403 });
		}

		const pair = new WebSocketPair();
		const client = pair[0];
		const server = pair[1];
		server.accept();

		const socket = connect({ hostname: dst, port: 443 });
		const tcpReader = socket.readable.getReader();
		const tcpWriter = socket.writable.getWriter();

		server.addEventListener("message", async (event) => {
			try {
				await tcpWriter.write(await toBytes(event.data));
			} catch {
				try {
					server.close(1011, "tcp write failed");
				} catch {}
			}
		});

		server.addEventListener("close", async () => {
			try {
				await tcpWriter.close();
			} catch {}
			try {
				socket.close();
			} catch {}
		});

		(async () => {
			try {
				while (true) {
					const { value, done } = await tcpReader.read();
					if (done) {
						break;
					}
					if (value) {
						server.send(value);
					}
				}
			} catch {
			} finally {
				try {
					server.close();
				} catch {}
				try {
					tcpReader.releaseLock();
				} catch {}
				try {
					socket.close();
				} catch {}
			}
		})();

		return new Response(null, { status: 101, webSocket: client });
	},
};
