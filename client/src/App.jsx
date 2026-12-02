import { useEffect, useState } from "react";
import { IAMService } from "@tidecloak/js";
import config from "../tidecloak.json"; // the public client's adapter config

// keep the token fresh while the page stays open
IAMService.on("tokenExpired", () => IAMService.updateToken().catch(() => IAMService.doLogin()));

// Log in with a DPoP-bound token. Started once at module load, not per render.
const login = IAMService.init(config, {
  // must match a redirect URI registered on the browser-login-page client: <origin>/auth/redirect
  redirectUri: `${window.location.origin}/auth/redirect`,
  onLoad: "login-required",
  checkLoginIframe: false,
  setupRequestEnclave: false,
  dpopConfig: { mode: "strict", alg: "EdDSA" },
});

// One helper for every API call. IAMService.fetch adds the DPoP proof and answers Asgard's delegation challenge.
async function api(path, options = {}) {
  const response = await IAMService.fetch(path, {
    ...options,
    headers: {
      Authorization: `Bearer ${IAMService.getToken()}`,
      "Content-Type": "application/json",
      ...(options.headers || {}),
    },
  });
  const text = await response.text();
  const body = text ? JSON.parse(text) : null;
  if (response.status === 202) return { pending: true, message: body?.message };
  if (!response.ok) {
    const code = response.headers.get("Asgard-Exception");
    const detail = body?.message ?? body?.title ?? text;
    throw new Error(`${response.status}${code ? ` ${code}` : ""}: ${detail}`);
  }
  return body;
}

export default function App() {
  const [ready, setReady] = useState(false);
  const [user, setUser] = useState("");
  const [notes, setNotes] = useState([]);
  const [selectedId, setSelectedId] = useState(null); // null = a new note
  const [title, setTitle] = useState("");
  const [body, setBody] = useState("");
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState(null); // { text, error }
  const [chat, setChat] = useState([]);
  const [question, setQuestion] = useState("");

  async function run(task) {
    setBusy(true);
    setNotice(null);
    try {
      return await task();
    } catch (error) {
      setNotice({ text: error.message, error: true });
      return undefined;
    } finally {
      setBusy(false);
    }
  }

  async function loadNotes() {
    const result = await run(() => api("/api/notes"));
    if (!result) return;
    if (result.pending) return setNotice({ text: result.message });
    setNotes(result);
  }

  useEffect(() => {
    login.then(
      () => {
        setUser(IAMService.getName());
        setReady(true);
        loadNotes();
      },
      (error) => setNotice({ text: error.message, error: true }),
    );
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  function open(note) {
    setSelectedId(note.id);
    setTitle(note.title);
    setBody(note.body);
    setNotice(null);
  }

  function newNote() {
    setSelectedId(null);
    setTitle("");
    setBody("");
    setNotice(null);
  }

  async function save(event) {
    event.preventDefault();
    const method = selectedId ? "PUT" : "POST";
    const path = selectedId ? `/api/notes/${selectedId}` : "/api/notes";
    const result = await run(() => api(path, { method, body: JSON.stringify({ title, body }) }));
    if (!result) return;
    if (result.pending) return setNotice({ text: result.message });
    setSelectedId(result.id);
    setNotice({ text: "Saved. Locked by Tide; the server stored only ciphertext." });
    await loadNotes();
  }

  async function remove() {
    if (!selectedId || !window.confirm("Delete this note?")) return;
    const result = await run(() => api(`/api/notes/${selectedId}`, { method: "DELETE" }));
    if (result === undefined) return;
    newNote();
    await loadNotes();
  }

  async function ask(event) {
    event.preventDefault();
    const message = question.trim();
    if (!message) return;
    setQuestion("");
    setChat((c) => [...c, { who: "You", text: message }]);
    const result = await run(() => api("/api/agent", { method: "POST", body: JSON.stringify({ message }) }));
    if (!result) return;
    const reply = result.pending ? result.message : result.reply;
    setChat((c) => [...c, { who: "Agent", text: reply }]);
    if (!result.pending) await loadNotes();
  }

  if (!ready) {
    return (
      <main>
        <p>{notice ? notice.text : "Logging in..."}</p>
      </main>
    );
  }

  return (
    <>
      <header>
        <h1>Tide Notes</h1>
        <span className="muted">Signed in as {user}</span>
      </header>

      <main>
        <section>
          <h2>Notes</h2>
          <button className="primary" onClick={newNote} disabled={busy} style={{ width: "100%", marginBottom: 10 }}>
            New note
          </button>
          <ul>
            {notes.map((note) => (
              <li key={note.id}>
                <button onClick={() => open(note)} disabled={busy}>
                  {note.title}
                </button>
              </li>
            ))}
          </ul>
          {notes.length === 0 && <p className="muted">No notes yet.</p>}
        </section>

        <section>
          <h2>{selectedId ? "Edit note" : "New note"}</h2>
          {notice && <div className={`notice ${notice.error ? "error" : ""}`}>{notice.text}</div>}
          <form onSubmit={save}>
            <input value={title} onChange={(e) => setTitle(e.target.value)} placeholder="Title" maxLength={200} required />
            <textarea value={body} onChange={(e) => setBody(e.target.value)} placeholder="Write here..." maxLength={20000} />
            <div className="row">
              <button className="primary" disabled={busy}>Save</button>
              {selectedId && <button type="button" onClick={remove} disabled={busy}>Delete</button>}
            </div>
          </form>
        </section>

        <section>
          <h2>Ask the notes agent</h2>
          <div className="chat">
            {chat.length === 0 && <p className="muted">Try: "find my notes about the budget" or "save a note titled Ideas with ...".</p>}
            {chat.map((m, i) => (
              <div key={i}>
                <div className="who">{m.who}</div>
                <p>{m.text}</p>
              </div>
            ))}
          </div>
          <form onSubmit={ask} className="row">
            <input value={question} onChange={(e) => setQuestion(e.target.value)} placeholder="Ask about your notes" maxLength={4000} />
            <button className="primary" disabled={busy}>Send</button>
          </form>
        </section>
      </main>
    </>
  );
}
