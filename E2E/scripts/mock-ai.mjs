// A deterministic stand-in for the OpenAI-compatible API the app talks to (OpenRouter).
//
// The application is pointed at it with OpenRouter__BaseUrl, so tutor chat, OCR and grading
// run through the real controllers, services and browser code; only the model's answer is
// scripted. Tests control it over a small HTTP API and can read back what the app sent.
//
//   POST /chat/completions   the OpenAI-compatible endpoint the app calls
//   POST /__script           set replies and delays (see `defaults` below for the fields)
//   POST /__reset            clear scripted replies and recorded requests
//   GET  /__requests?kind=   what the app sent: [{ kind, system, user, stream }]
//   GET  /health             readiness probe
//   POST /recaptcha/siteverify  a stand-in for Google's reCAPTCHA v3 siteverify (ReCaptcha__VerifyUrl): the token
//                            "e2e-recaptcha-token" passes with score recaptchaScore and action "login"; any other fails
//
// Request kinds: tutor (streamed), ocr, eval (step grading), verify (second opinion),
// answer (typed-answer / choice grading), sketch (marking a drawn answer), import (question import),
// cambridge-paper / cambridge-ms (reading a Cambridge question paper / mark scheme), cambridge-topics (suggesting
// topics from stored text), other.
//
// Environment: E2E_MOCK_AI_PORT (default 5199), E2E_MOCK_AI_HOST (default 127.0.0.1; CI uses 0.0.0.0
// so a container can reach it through host.docker.internal).
import { createServer } from "node:http";

const port = Number(process.env.E2E_MOCK_AI_PORT ?? 5199);
const host = process.env.E2E_MOCK_AI_HOST ?? "127.0.0.1";

const defaults = () => ({
  tutorChunks: ["Here is a hint."],
  tutorDelayMs: 15,
  recaptchaScore: 0.9, // what the reCAPTCHA v3 stand-in scores a sign-in (below 0.5 is refused)
  ocrDelayMs: 0,    // hold the OCR answer back, to leave time to look at the waiting screen
  evalDelayMs: 0,   // the same for the step-grading answer
  cambridgeDelayMs: 0, // hold a Cambridge paper / mark scheme reading back, to see the progress and the game
  ocr: { detectedProblem: "", steps: [{ number: 1, text: "$x = 1$" }] },
  // Scripted model answers. When unset the mock behaves as an agreeable grader: every step "correct".
  evalReply: null,    // { steps: [{ number, text?, status, explanation }], overall, expectedAnswer, summary }
  verifyReply: null,  // { overall, agrees, confidence, notes, steps?: [{ number, status, explanation }] }
  answerReply: null,  // { correct, feedback } — or an array, one entry per call (the last repeats)
  answerRules: null,  // [{ match, correct, marks, feedback }]: marks each item of a batch by the student's answer
  answerDelayMs: 0, // hold a typed-answer check back, to see a hand-in that is saved while its marking runs
  answerStatus: null, // an HTTP error status for typed-answer grading (e.g. 500): the AI "fails"
  evalStatus: null,   // the same for marking steps / a photographed solution (e.g. 503)
  tutorStatus: null,  // the same for the AI tutor's streamed reply (e.g. 503)
  sketchReply: null,  // { correct, marks, confidence, feedback } for a drawn answer
  importReply: null,  // the question list an import (PDF / photo) returns, as an array
  cambridgePaperReply: null,   // { questions: [...] } for "Import Cambridge Paper" step 1
  cambridgeSchemeReply: null,  // { rows: [...], topics?: [...] } for step 2
  cambridgeTopicsReply: null,  // { topics: [{ part, topic, topicConfidence }] } for "Suggest missing topics"
  cambridgeStatus: null        // an HTTP error status for both readings (e.g. 503): the AI is "down"
});

let script = defaults();
let requests = [];
let answerCalls = 0;

const readBody = req => new Promise((resolve, reject) => {
  const parts = [];
  req.on("data", chunk => parts.push(chunk));
  req.on("end", () => resolve(Buffer.concat(parts).toString("utf8")));
  req.on("error", reject);
});

const json = (res, status, value) => {
  res.writeHead(status, { "Content-Type": "application/json" });
  res.end(JSON.stringify(value));
};

// Like OpenRouter with usage reporting on: tokens and a cost for every reply.
const completion = content => ({
  id: "gen-mock-" + Math.random().toString(36).slice(2, 10),
  choices: [{ message: { role: "assistant", content } }],
  usage: { prompt_tokens: 1000, completion_tokens: 200, cost: 0.002 }
});
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

function describe(body) {
  const messages = body.messages ?? [];
  const system = messages.filter(m => m.role === "system").map(m => String(m.content)).join("\n");
  const last = messages[messages.length - 1] ?? {};
  const hasImage = Array.isArray(last.content) && last.content.some(part => part.type === "image_url");
  const user = Array.isArray(last.content)
    ? last.content.filter(part => part.type === "text").map(part => part.text).join("\n")
    : String(last.content ?? "");

  let kind = "other";
  if (body.stream === true) kind = "tutor";
  else if (hasImage && system.includes("OCR engine")) kind = "ocr";
  else if (hasImage && system.includes("marking a student's sketch")) kind = "sketch";
  else if (system.includes("expert math teacher")) kind = "eval";
  else if (system.includes("exam moderator")) kind = "verify";
  else if (system.includes("grading students' typed answers")) kind = "answer";
  else if (system.includes("expert educator assistant")) kind = "import";
  else if (system.includes("Cambridge Question Paper reader")) kind = "cambridge-paper";
  else if (system.includes("Cambridge Mark Scheme reader")) kind = "cambridge-ms";
  else if (system.includes("Cambridge topic classifier")) kind = "cambridge-topics";
  return { kind, system, user, stream: body.stream === true };
}

// "Student's steps:\n1. text\n2. text" -> [{ number, text }]
function parseSteps(user) {
  const block = user.split("Student's steps:")[1] ?? "";
  return block.split("\n")
    .map(line => /^(\d+)\.\s(.*)$/.exec(line))
    .filter(Boolean)
    .map(m => ({ number: Number(m[1]), text: m[2] }));
}

async function chatCompletions(req, res) {
  const body = JSON.parse(await readBody(req) || "{}");
  const seen = describe(body);
  requests.push(seen);

  if (seen.kind === "tutor") {
    if (script.tutorStatus) return json(res, script.tutorStatus, { error: { message: "mock AI failure" } });
    res.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" });
    for (const piece of script.tutorChunks) {
      res.write(`data: ${JSON.stringify({ choices: [{ delta: { content: piece } }] })}\n\n`);
      await sleep(script.tutorDelayMs);
    }
    res.write("data: [DONE]\n\n");
    res.end();
    return;
  }

  if (seen.kind === "ocr") {
    await sleep(script.ocrDelayMs);
    return json(res, 200, completion(JSON.stringify(script.ocr)));
  }

  if (seen.kind === "eval") {
    await sleep(script.evalDelayMs);
    if (script.evalStatus) return json(res, script.evalStatus, { error: { message: "mock AI failure" } });
    if (script.evalReply) return json(res, 200, completion(JSON.stringify(script.evalReply)));
    const steps = parseSteps(seen.user).map(s => ({ ...s, status: "correct", explanation: "" }));
    return json(res, 200, completion(JSON.stringify({
      steps, overall: "correct", expectedAnswer: "x = 5/2 or x = 1/2", summary: "All steps are correct."
    })));
  }

  if (seen.kind === "verify") {
    const reply = script.verifyReply ?? { overall: "correct", agrees: true, confidence: 0.95, notes: "Agreed." };
    return json(res, 200, completion(JSON.stringify(reply)));
  }

  if (seen.kind === "answer") {
    await sleep(script.answerDelayMs);
    if (script.answerStatus) return json(res, script.answerStatus, { error: { message: "mock AI failure" } });
    // answerRules: mark every item of the batch by what the student wrote — the first rule whose `match` (a regular
    // expression, case-insensitive) finds the student's answer gives { correct, marks, feedback }; no rule: 0 marks.
    if (Array.isArray(script.answerRules)) {
      // The app writes its prompt with the server's line endings (CRLF on Windows).
      const items = [...seen.user.replace(/\r\n/g, "\n").matchAll(/^Item (\d+):\n([\s\S]*?)(?=^Item \d+:|$(?![\s\S]))/gm)].map(m => {
        // As typed in the math field (LaTeX), without \left \right, thin spaces and spaces: "(0,9)", "4(x-1)^{2}+2".
        const answer = (/^Student's answer: ([\s\S]*?)\s*$/m.exec(m[2])?.[1] ?? "").replace(/\\left|\\right|\\[,;:! ]|\s/g, "");
        const rule = script.answerRules.find(r => new RegExp(r.match, "i").test(answer));
        return { index: Number(m[1]), correct: rule?.correct ?? false, marks: rule?.marks ?? 0,
                 feedback: rule?.feedback ?? "This is not the expected answer." };
      });
      return json(res, 200, completion(JSON.stringify(items)));
    }
    // "Item 2:" -> the question index the app is asking about.
    const index = Number(/Item (\d+):/.exec(seen.user)?.[1] ?? 0);
    const replies = Array.isArray(script.answerReply) ? script.answerReply : [script.answerReply ?? { correct: true, feedback: "That is right." }];
    const reply = replies[Math.min(answerCalls++, replies.length - 1)];
    return json(res, 200, completion(JSON.stringify([{ index, ...reply }])));
  }

  if (seen.kind === "sketch") {
    const reply = script.sketchReply ?? { correct: true, marks: 1, confidence: 0.9, feedback: "The sketch shows the right shape." };
    return json(res, 200, completion(JSON.stringify(reply)));
  }

  if (seen.kind === "import") return json(res, 200, completion(JSON.stringify(script.importReply ?? [])));

  if (seen.kind === "cambridge-topics") {
    if (script.cambridgeStatus) return json(res, script.cambridgeStatus, { error: { message: "mock AI failure" } });
    return json(res, 200, completion(JSON.stringify(script.cambridgeTopicsReply ?? { topics: [] })));
  }
  if (seen.kind === "cambridge-paper" || seen.kind === "cambridge-ms") {
    await sleep(script.cambridgeDelayMs);
    if (script.cambridgeStatus) return json(res, script.cambridgeStatus, { error: { message: "mock AI failure" } });
    const reply = seen.kind === "cambridge-paper" ? script.cambridgePaperReply : script.cambridgeSchemeReply;
    return json(res, 200, completion(JSON.stringify(reply ?? (seen.kind === "cambridge-paper" ? { questions: [] } : { rows: [] }))));
  }

  return json(res, 200, completion("{}"));
}

createServer(async (req, res) => {
  try {
    const url = new URL(req.url ?? "/", "http://localhost");
    if (req.method === "GET" && url.pathname === "/health") return json(res, 200, { status: "ok" });
    if (req.method === "POST" && url.pathname === "/chat/completions") return await chatCompletions(req, res);
    if (req.method === "POST" && url.pathname === "/recaptcha/siteverify") {
      const form = new URLSearchParams(await readBody(req));
      const ok = form.get("secret") === "e2e-recaptcha-secret" && form.get("response") === "e2e-recaptcha-token";
      return json(res, 200, ok
        ? { success: true, score: script.recaptchaScore, action: "login", hostname: "127.0.0.1", challenge_ts: new Date().toISOString() }
        : { success: false, "error-codes": ["invalid-input-response"] });
    }

    if (req.method === "POST" && url.pathname === "/__reset") {
      script = defaults();
      requests = [];
      answerCalls = 0;
      return json(res, 200, { ok: true });
    }
    if (req.method === "POST" && url.pathname === "/__script") {
      script = { ...script, ...JSON.parse(await readBody(req) || "{}") };
      answerCalls = 0;
      return json(res, 200, { ok: true });
    }
    if (req.method === "GET" && url.pathname === "/__requests") {
      const kind = url.searchParams.get("kind");
      return json(res, 200, kind ? requests.filter(r => r.kind === kind) : requests);
    }
    json(res, 404, { error: "not found" });
  } catch (error) {
    json(res, 500, { error: String(error) });
  }
}).listen(port, host, () => console.log(`mock AI listening on http://${host}:${port}`));
