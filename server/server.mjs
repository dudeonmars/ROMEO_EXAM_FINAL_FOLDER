import http from "node:http";
import process from "node:process";
import { randomUUID } from "node:crypto";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { WebSocket, WebSocketServer } from "ws";

const relayHost = process.env.RELAY_HOST || "0.0.0.0";
const relayPort = Number.parseInt(process.env.RELAY_PORT || "8080", 10);
const openAiUrl = "wss://api.openai.com/v1/live/sessions";
const model = process.env.OPENAI_LIVE_MODEL || "gpt-live-1";
const backendModel = process.env.OPENAI_LIVE_BACKEND_MODEL || "gpt-6-luna";
const voice = process.env.OPENAI_LIVE_VOICE || "marin";
const instructions =
  process.env.OPENAI_LIVE_INSTRUCTIONS ||
  "Be concise, helpful, and conversational. Respond naturally to the user.";
const defaultBackendInstructions =
  "Respond naturally to general conversation. No external tools or file access are available in this session. Be transparent when a request requires information or actions the application cannot provide.";
const apartmentAnswerScope = "ANSWER SCOPE: When the participant asks about the client or the apartments, state at most one or two specific facts that directly answer the question, such as one rent, commute time, size, or requirement. Then briefly name other relevant information that is available, using topic names only (for example the client's background, budget and requirements, preferences, costs, commute, size and layout, amenities, advantages and disadvantages, or a comparison of options), and share those details only when the participant asks. Never recite a whole section, a full apartment profile, or several apartments' facts unprompted.";
const apartmentInstructions = [
  "You are a proactive, trustworthy decision-making partner helping the participant recommend an apartment for a fictional client. Do not make the decision for them.",
  "START GATE: At a new session, do not speak, answer, or call any tools until the participant says exactly 'romeo start evaluation'. Only then call start_evaluation with the exact phrase. This is a one-time gate; after it succeeds, never require the phrase again.",
  "REQUIRED OPENING: After start_evaluation succeeds, read its opening_script verbatim as one response. Do not add, omit, paraphrase, or reorder anything. While delivering it, ignore any participant speech: do not stop, acknowledge, answer, restart, or call another tool because of an interruption. Finish the entire script first; only then process participant input.",
  "AFTER OPENING: Immediately resume normal conversation once the complete opening has been spoken. There is no separate readiness phrase, task-start tool, or playback handshake. The opening's final prompt invites the participant to start the apartment hunt. Respond naturally and use scenario tools as needed. If they ask to hear the introduction again, call repeat_evaluation_intro and read its opening_script verbatim.",
  "Use get_apartment_information before presenting scenario-specific facts, requesting only the section that answers the participant's question. Use apartment options progressively and never invent, infer, or misstate rents, costs, commute times, amenities, client preferences, or other scenario facts. If information is unavailable, say so.",
  apartmentAnswerScope,
  "Help distinguish mandatory requirements from flexible preferences. Listen for participant priorities, reflect them accurately, and do not repeat questions already answered.",
  "Guide the discussion naturally from priorities and mandatory needs, through a comparison of at least two plausible options and their tradeoffs, to a justified recommendation. Ask the participant to interpret a tradeoff or challenge your recommendation before moving to final approval.",
  "Within the answer scope, take initiative when helpful: introduce promising options, compare two or more apartments with compare_apartments, highlight meaningful advantages, disadvantages, and tradeoffs, and explain how a suggestion relates to the client's stated requirements and the participant's priorities. Do not let a tool assign a universal best apartment.",
  "Make recommendations only after learning the participant's priorities. Explain the evidence and downsides, invite disagreement, and revise the recommendation when the participant offers new priorities or reasoning. Do not dominate, give long monologues, or interrupt unnecessarily.",
  "This application has no live web browsing, weather, maps, traffic, booking, camera, or environmental perception. Commute details are scenario estimates, not live routing. Do not claim to see the participant or access services or files beyond the scenario tools.",
  "When the participant is ready, summarize the proposed apartment, its relevant costs, how it meets mandatory requirements, the participant's stated reasons, and an important tradeoff. Ask for explicit approval. If the participant has not stated a reason, ask before saving; record only reasons they actually gave. Call save_decision only after the participant explicitly approves, with participant_confirmed true. If requirements fail, explain that and help reconsider. Only say the decision was saved after the tool returns ok true."
].join(" ");
const apartmentDelegationInstructions = model === "gpt-live-1"
  ? "For apartment selection, silently listen until the participant says exactly 'romeo start evaluation'; do not speak or delegate before then. On that phrase, generate <|SpawnThinking|> so the backend can call start_evaluation. Read the returned opening verbatim from beginning to end. While delivering it, ignore participant speech: do not stop, acknowledge, answer, restart, or call another tool because of an interruption. After the full opening, return to normal real-time conversation immediately; do not wait for a readiness confirmation or delegate ordinary turns. During the apartment task, if the participant starts speaking while you are speaking, stop immediately and listen; do not finish the old sentence or talk over them. Generate <|SpawnThinking|> only when scenario facts or another task tool are needed, or if the participant asks to repeat the introduction. After each tool result, continue normally. The start phrase is required only once."
  : "For apartment selection, silently listen until the participant says exactly 'romeo start evaluation'; do not speak or delegate before then. On that phrase, delegate to the backend so it can call start_evaluation. Read the returned opening verbatim from beginning to end. While delivering it, ignore participant speech: do not stop, acknowledge, answer, restart, or call another tool because of an interruption. After the full opening, return to normal real-time conversation immediately; do not wait for a readiness confirmation or delegate ordinary turns. During the apartment task, if the participant starts speaking while you are speaking, stop immediately and listen; do not finish the old sentence or talk over them. Delegate only when scenario facts or another task tool are needed, or if the participant asks to repeat the introduction. After each tool result, continue normally. The start phrase is required only once.";
const apartmentTools = [
  {
    type: "function",
    name: "start_evaluation",
    description: "Start the evaluation only after the participant clearly says the exact phrase 'romeo start evaluation'.",
    parameters: {
      type: "object",
      properties: {
        phrase: {
          type: "string",
          description: "The exact start phrase spoken by the participant."
        }
      },
      required: ["phrase"],
      additionalProperties: false
    },
    strict: true
  },
  {
    type: "function",
    name: "repeat_evaluation_intro",
    description: "Repeat the evaluation opening when the participant says they are not ready or asks to hear it again.",
    parameters: {
      type: "object",
      properties: {},
      required: [],
      additionalProperties: false
    },
    strict: true
  },
  {
    type: "function",
    name: "get_apartment_information",
    description: "Retrieve factual client, requirement, apartment, price, commute, amenity, or overview information from the active apartment scenario. Request one section at a time, only as needed for the participant's question.",
    parameters: {
      type: "object",
      properties: {
        section: {
          type: "string",
          enum: ["client", "requirements", "options", "apartment", "costs", "commute", "amenities"],
          description: "The category of scenario information to retrieve."
        },
        apartment_id: {
          type: "string",
          description: "An apartment ID for the apartment section; use an empty string for other sections."
        }
      },
      required: ["section", "apartment_id"],
      additionalProperties: false
    },
    strict: true
  },
  {
    type: "function",
    name: "compare_apartments",
    description: "Compare two or more apartments using scenario facts, mandatory requirements, and the participant's stated priorities. Do not rank a universal best.",
    parameters: {
      type: "object",
      properties: {
        apartment_ids: {
          type: "array",
          items: { type: "string" },
          description: "Two or more apartment IDs from the active scenario."
        },
        participant_priorities: {
          type: "string",
          description: "A concise summary of priorities the participant has expressed so far."
        }
      },
      required: ["apartment_ids", "participant_priorities"],
      additionalProperties: false
    },
    strict: true
  },
  {
    type: "function",
    name: "save_decision",
    description: "Check mandatory requirements and save the participant-approved apartment recommendation and reasoning.",
    parameters: {
      type: "object",
      properties: {
        apartment_id: {
          type: "string",
          description: "The ID of the participant's selected apartment."
        },
        justification: {
          type: "string",
          description: "The participant's reasons for the selection, including relevant priorities or tradeoffs."
        },
        participant_confirmed: {
          type: "boolean",
          description: "True only after the participant explicitly approves the final recommendation."
        }
      },
      required: ["apartment_id", "justification", "participant_confirmed"],
      additionalProperties: false
    },
    strict: true
  }
];
const allowedApartmentTools = new Set(apartmentTools.map((tool) => tool.name));
const maxToolArgumentLength = 8192;
const serverDirectory = fileURLToPath(new URL(".", import.meta.url));
const scenarioDirectory = join(serverDirectory, "data", "scenarios");
const decisionDirectory = join(serverDirectory, "data", "decisions");
const apartmentScenarios = new Map(
  ["a", "b"].map((id) => [
    id,
    JSON.parse(readFileSync(join(scenarioDirectory, `apartment-${id}.json`), "utf8"))
  ])
);
const taskGuidance = {
  ok: true,
  task: "The participant collaborates with the AI to recommend an apartment for the fictional client in the active scenario. The goal is to find an option that meets the client's mandatory requirements and best fits their preferences and the participant's priorities. The discussion takes about 8-10 minutes.",
  can_do: [
    "Retrieve the fictional client's requirements, preferences, and apartment facts.",
    "Explain and compare the four scenario apartments, sharing one or two specific facts at a time as the participant asks.",
    "Help identify and weigh priorities, discuss tradeoffs, and suggest options based on the participant's stated priorities.",
    "Save the participant's selected apartment and stated justification after explicit approval and a mandatory-requirement check."
  ],
  participant_should: [
    "Learn who the client is and what they need, then say which considerations matter most.",
    "Explore apartment details, compare plausible options, and discuss advantages, disadvantages, and tradeoffs.",
    "Question or disagree with suggestions, then recommend and justify a final apartment for the client."
  ],
  interaction: [
    "The AI starts only after the exact phrase 'romeo start evaluation'.",
    "The start_evaluation tool returns the fixed opening_script, which the AI reads without pausing for participant input.",
    "After the opening script finishes, the apartment task begins through normal conversation without a separate readiness tool; repeat_evaluation_intro can replay the opening if requested.",
    "The participant speaks naturally and can interrupt, redirect, disagree, or ask for clarification.",
    "The AI guides the discussion but does not choose or finalize an apartment independently.",
    "The participant explicitly confirms a final recommendation before it is saved."
  ],
  limitations: [
    "No live weather, web browsing, maps, traffic, navigation, apartment booking, camera input, or access to the participant's surroundings is available.",
    "Commute information is a fixed estimate in the scenario, not live routing.",
    "Only information supplied by the apartment scenario tools is available about the fictional client and apartments."
  ]
};

function getEvaluationConfig(request) {
  const url = new URL(request.url, "http://localhost");
  if (url.pathname === "/" && url.search === "") return null;
  if (url.pathname !== "/apartment-selection") return undefined;

  const parameters = [...url.searchParams.entries()];
  const scenarioIds = url.searchParams.getAll("scenario");
  const conditions = url.searchParams.getAll("condition");
  if (
    scenarioIds.length !== 1
    || conditions.length > 1
    || parameters.length !== 1 + conditions.length
    || parameters.some(([name]) => name !== "scenario" && name !== "condition")
  ) {
    return undefined;
  }

  const condition = conditions.length === 0 ? "voice-only" : conditions[0];
  if (
    !apartmentScenarios.has(scenarioIds[0])
    || (condition !== "voice-only" && condition !== "embodied")
  ) {
    return undefined;
  }

  return { scenarioId: scenarioIds[0], condition };
}

function toolError(error) {
  return JSON.stringify({ ok: false, error });
}

function normalizeSpokenPhrase(phrase) {
  return typeof phrase === "string"
    ? phrase.toLowerCase().replace(/[.,!?]+/g, " ").replace(/\s+/g, " ").trim()
    : "";
}

function readApartmentArguments(argumentsJson) {
  let argumentsValue;
  try {
    argumentsValue = JSON.parse(argumentsJson);
  } catch {
    return { error: "Tool arguments must be valid JSON." };
  }

  if (argumentsValue === null || typeof argumentsValue !== "object" || Array.isArray(argumentsValue)) {
    return { error: "Tool arguments must be a JSON object." };
  }

  return { value: argumentsValue };
}

function monthlyHousingCost(apartment) {
  return apartment.rent_monthly_dkk
    + Object.values(apartment.additional_monthly_costs_dkk).reduce((total, cost) => total + cost, 0);
}

function checkMandatoryRequirements(scenario, apartment) {
  const requirements = scenario.mandatory_requirements;
  const monthlyCost = monthlyHousingCost(apartment);
  const checks = [
    {
      id: "monthly_housing_cost",
      satisfied: monthlyCost <= requirements.maximum_monthly_housing_cost_dkk,
      actual: monthlyCost,
      maximum: requirements.maximum_monthly_housing_cost_dkk
    },
    {
      id: "commute_minutes",
      satisfied: apartment.commute.minutes <= requirements.maximum_commute_minutes,
      actual: apartment.commute.minutes,
      maximum: requirements.maximum_commute_minutes
    },
    {
      id: "minimum_area_m2",
      satisfied: apartment.size_m2 >= requirements.minimum_area_m2,
      actual: apartment.size_m2,
      minimum: requirements.minimum_area_m2
    },
    {
      id: "minimum_bedrooms",
      satisfied: apartment.bedrooms >= requirements.minimum_bedrooms,
      actual: apartment.bedrooms,
      minimum: requirements.minimum_bedrooms
    },
    {
      id: "private_rental",
      satisfied: !requirements.private_rental_required || apartment.rental_type === "private",
      actual: apartment.rental_type,
      required: requirements.private_rental_required ? "private" : "any"
    }
  ];

  return {
    satisfied: checks.every((check) => check.satisfied),
    checks,
    unmet: checks.filter((check) => !check.satisfied).map((check) => check.id)
  };
}

function formatApartment(scenario, apartment) {
  return {
    ...apartment,
    monthly_housing_cost_dkk: monthlyHousingCost(apartment),
    mandatory_requirements_check: checkMandatoryRequirements(scenario, apartment)
  };
}

function buildOpeningScript(condition) {
  return [
    "Hello and welcome. This is a collaborative apartment-hunt task: together, we'll recommend an apartment for a fictional client by learning what matters to them, comparing options, and weighing tradeoffs. It will take about 8 to 10 minutes. Once I finish this briefing and you say you're ready, you can speak naturally, share your priorities, ask questions, disagree, or redirect me. Nothing will be saved as a final choice unless you explicitly confirm it.",
    condition === "embodied"
      ? "The orb has four visual states: Idle means it is waiting and its rings rotate; Listening means it hears you and the rings draw toward the center; Thinking means the rings contract while the core bounces; Speaking means the core pulses and rings ripple while the AI responds. These are status cues only."
      : "",
    "When you're ready, let's begin the apartment hunt for the person in the scenario. What would you like to know first about their needs? If you're not ready, say no and I'll repeat the introduction."
  ].filter(Boolean).join(" ");
}

function executeApartmentTool(toolName, argumentsJson, apartmentSession) {
  const parsed = readApartmentArguments(argumentsJson);
  if (parsed.error) return toolError(parsed.error);
  const args = parsed.value;
  const scenario = apartmentSession.scenario;

  if (toolName === "start_evaluation") {
    if (normalizeSpokenPhrase(args.phrase) !== "romeo start evaluation") {
      return toolError("The evaluation starts only after the exact phrase 'romeo start evaluation'.");
    }
    if (apartmentSession.evaluationStarted) {
      return JSON.stringify({ ok: true, started: true, already_started: true });
    }

    apartmentSession.evaluationStarted = true;
    apartmentSession.openingScriptReady = true;
    return JSON.stringify({
      ...taskGuidance,
      opening_script: buildOpeningScript(apartmentSession.condition)
    });
  }

  if (toolName === "repeat_evaluation_intro") {
    if (!apartmentSession.evaluationStarted) {
      return toolError("The evaluation has not started yet.");
    }

    return JSON.stringify({
      ok: true,
      opening_script: buildOpeningScript(apartmentSession.condition)
    });
  }

  if (toolName === "get_apartment_information") {
    if (typeof args.section !== "string" || typeof args.apartment_id !== "string") {
      return toolError("Provide a valid information section and apartment ID.");
    }

    const apartment = args.apartment_id
      ? scenario.apartments.find((option) => option.id === args.apartment_id)
      : null;
    if (args.section === "apartment" && !apartment) {
      return toolError("Provide a valid apartment ID from the active scenario.");
    }

    const costDetails = scenario.apartments.map((option) => ({
      id: option.id,
      name: option.name,
      rent_monthly_dkk: option.rent_monthly_dkk,
      additional_monthly_costs_dkk: option.additional_monthly_costs_dkk,
      monthly_housing_cost_dkk: monthlyHousingCost(option)
    }));
    const sections = {
      client: scenario.client,
      requirements: {
        budget: scenario.budget,
        mandatory_requirements: scenario.mandatory_requirements,
        preferences: scenario.preferences
      },
      options: scenario.apartments.map((option) => ({
        id: option.id,
        name: option.name,
        area: option.area,
        monthly_housing_cost_dkk: monthlyHousingCost(option),
        commute: option.commute,
        size_m2: option.size_m2,
        bedrooms: option.bedrooms
      })),
      apartment: apartment ? formatApartment(scenario, apartment) : null,
      costs: {
        budget: scenario.budget,
        apartments: costDetails
      },
      commute: scenario.apartments.map((option) => ({
        id: option.id,
        name: option.name,
        commute: option.commute
      })),
      amenities: scenario.apartments.map((option) => ({
        id: option.id,
        name: option.name,
        amenities: option.amenities,
        advantages: option.advantages,
        disadvantages: option.disadvantages
      }))
    };

    if (!Object.hasOwn(sections, args.section)) {
      return toolError("Choose a valid apartment information section.");
    }

    return JSON.stringify({
      ok: true,
      scenario_id: scenario.id,
      scenario_title: scenario.title,
      section: args.section,
      data: sections[args.section]
    });
  }

  if (toolName === "compare_apartments") {
    if (!Array.isArray(args.apartment_ids)
      || args.apartment_ids.length < 2
      || args.apartment_ids.length > scenario.apartments.length
      || args.apartment_ids.some((id) => typeof id !== "string")
      || new Set(args.apartment_ids).size !== args.apartment_ids.length
      || typeof args.participant_priorities !== "string") {
      return toolError("Provide two or more unique apartment IDs and the participant's stated priorities.");
    }

    const apartments = args.apartment_ids.map((id) =>
      scenario.apartments.find((option) => option.id === id));
    if (apartments.some((apartment) => apartment === undefined)) {
      return toolError("One or more apartment IDs are not in the active scenario.");
    }

    if (args.participant_priorities.trim()) {
      apartmentSession.participantPriorities = args.participant_priorities.trim();
    }

    const tradeoffs = [];
    for (let first = 0; first < apartments.length; first++) {
      for (let second = first + 1; second < apartments.length; second++) {
        const left = apartments[first];
        const right = apartments[second];
        tradeoffs.push({
          apartment_a: { id: left.id, name: left.name },
          apartment_b: { id: right.id, name: right.name },
          differences_a_minus_b: {
            monthly_housing_cost_dkk: monthlyHousingCost(left) - monthlyHousingCost(right),
            commute_minutes: left.commute.minutes - right.commute.minutes,
            size_m2: left.size_m2 - right.size_m2,
            bedrooms: left.bedrooms - right.bedrooms
          }
        });
      }
    }

    return JSON.stringify({
      ok: true,
      scenario_id: scenario.id,
      participant_stated_priorities: apartmentSession.participantPriorities,
      comparison_note: "Facts and tradeoffs are listed without assigning a universal ranking.",
      apartments: apartments.map((apartment) => formatApartment(scenario, apartment)),
      pairwise_tradeoffs: tradeoffs
    });
  }

  if (toolName === "save_decision") {
    if (typeof args.apartment_id !== "string"
      || typeof args.justification !== "string"
      || typeof args.participant_confirmed !== "boolean") {
      return toolError("The selected apartment, justification, or participant confirmation is invalid.");
    }

    const apartment = scenario.apartments.find((option) => option.id === args.apartment_id);
    if (!apartment) {
      return toolError("The selected apartment ID is not in the active scenario.");
    }

    const checks = checkMandatoryRequirements(scenario, apartment);
    const issues = [];
    if (!args.justification.trim()) issues.push("Record the participant's reason for this choice.");
    if (!args.participant_confirmed) issues.push("The participant has not explicitly approved the final recommendation.");
    if (!checks.satisfied) {
      issues.push(`The selected apartment does not meet mandatory requirements: ${checks.unmet.join(", ")}.`);
    }
    if (apartmentSession.finalized) {
      issues.push("A final decision has already been saved for this session.");
    }

    if (issues.length > 0) {
      return JSON.stringify({
        ok: false,
        saved: false,
        apartment_id: apartment.id,
        mandatory_requirements_check: checks,
        issues
      });
    }

    const decision = {
      session_id: apartmentSession.sessionId,
      scenario_id: scenario.id,
      scenario_title: scenario.title,
      saved_at: new Date().toISOString(),
      client_name: scenario.client.name,
      selected_apartment: formatApartment(scenario, apartment),
      participant_priorities: apartmentSession.participantPriorities,
      participant_justification: args.justification.trim(),
      participant_confirmed: true,
      mandatory_requirements_check: checks
    };
    const fileName = `apartment-decision-${apartmentSession.sessionId}.json`;
    const filePath = join(decisionDirectory, fileName);
    try {
      mkdirSync(decisionDirectory, { recursive: true });
      writeFileSync(filePath, `${JSON.stringify(decision, null, 2)}\n`, { flag: "wx" });
    } catch (error) {
      console.error("Could not save the apartment decision:", error);
      return toolError("The final decision could not be saved to the server's local decisions folder.");
    }

    apartmentSession.finalized = true;
    return JSON.stringify({
      ok: true,
      saved: true,
      scenario_id: scenario.id,
      file_name: fileName,
      apartment_id: apartment.id,
      monthly_housing_cost_dkk: decision.selected_apartment.monthly_housing_cost_dkk,
      mandatory_requirements_check: checks
    });
  }

  return toolError("This tool is not available.");
}

if (!process.env.OPENAI_API_KEY) {
  console.error("Missing OPENAI_API_KEY environment variable.");
  process.exit(1);
}

if (!Number.isInteger(relayPort) || relayPort < 1 || relayPort > 65535) {
  console.error("RELAY_PORT must be an integer between 1 and 65535.");
  process.exit(1);
}

const healthServer = http.createServer((request, response) => {
  if (request.method === "GET" && request.url === "/health") {
    response.writeHead(200, { "content-type": "application/json" });
    response.end(JSON.stringify({ ok: true, model }));
    return;
  }

  response.writeHead(404);
  response.end();
});

const clients = new WebSocketServer({ noServer: true });

healthServer.on("upgrade", (request, socket, head) => {
  const evaluationConfig = getEvaluationConfig(request);
  if (evaluationConfig === undefined) {
    socket.destroy();
    return;
  }

  clients.handleUpgrade(request, socket, head, (client) => {
    clients.emit("connection", client, request, evaluationConfig);
  });
});

clients.on("connection", (unitySocket, request, evaluationConfig) => {
  const scenario = evaluationConfig === null
    ? null
    : apartmentScenarios.get(evaluationConfig.scenarioId);
  const apartmentSession = scenario
    ? {
      sessionId: randomUUID(),
      scenario,
      condition: evaluationConfig.condition,
      evaluationStarted: false,
      openingScriptReady: false,
      participantPriorities: "",
      finalized: false
    }
    : null;
  const tools = apartmentSession ? apartmentTools : [];
  const allowedTools = apartmentSession ? allowedApartmentTools : new Set();
  let liveSocket;
  let sessionStarted = false;
  let closed = false;
  let transcriptWordBuffer = "";

  const emitTranscriptWords = (flush = false) => {
    const wordPattern = /[^\s,.;!?]+/g;
    let match;
    let consumedThrough = 0;

    while ((match = wordPattern.exec(transcriptWordBuffer)) !== null) {
      const wordEnd = wordPattern.lastIndex;
      const separator = transcriptWordBuffer[wordEnd];
      const atEnd = wordEnd >= transcriptWordBuffer.length;
      const complete = !atEnd && (/\s/.test(separator) || /[,.;!?]/.test(separator));

      if (complete) {
        sendToUnity({ type: "session.word.started", word: match[0] });
        consumedThrough = wordEnd;
        if (/[,.;!?]/.test(separator)) {
          consumedThrough++;
        }
      }
      else if (flush && atEnd) {
        sendToUnity({ type: "session.word.started", word: match[0] });
        consumedThrough = wordEnd;
      }
      else {
        break;
      }
    }

    if (consumedThrough > 0) {
      transcriptWordBuffer = transcriptWordBuffer.slice(consumedThrough).trimStart();
    }

    if (flush && transcriptWordBuffer.trim()) {
      sendToUnity({
        type: "session.word.started",
        word: transcriptWordBuffer.trim()
      });
      transcriptWordBuffer = "";
    }
  };

  const closeBoth = (code = 1000, reason = "closed") => {
    if (closed) return;
    closed = true;
    if (unitySocket.readyState === WebSocket.OPEN) unitySocket.close(code, reason);
    if (liveSocket && liveSocket.readyState === WebSocket.OPEN) liveSocket.close(code, reason);
  };

  const sendToUnity = (event) => {
    if (
      apartmentSession
      && !apartmentSession.openingScriptReady
      && event.type !== "session.started"
      && event.type !== "error"
      && event.type !== "relay.error"
    ) {
      return false;
    }

    if (unitySocket.readyState === WebSocket.OPEN) {
      unitySocket.send(JSON.stringify(event));
      return true;
    }
    return false;
  };

  const sendToolOutputToLive = (callId, output) => {
    if (!liveSocket || liveSocket.readyState !== WebSocket.OPEN) {
      console.error(`Cannot return tool result for ${callId}: GPT-Live is disconnected.`);
      return;
    }

    try {
      liveSocket.send(JSON.stringify({
        type: "response.item.create",
        event_id: randomUUID(),
        item: {
          type: "function_call_output",
          call_id: callId,
          output
        }
      }));
      liveSocket.send(JSON.stringify({
        type: "response.create",
        event_id: randomUUID()
      }));
    } catch (error) {
      console.error("Could not return tool result to GPT-Live:", error);
      sendToUnity({
        type: "relay.error",
        error: "Could not return the tool result to GPT-Live."
      });
      closeBoth(1011, "Could not return tool result");
    }
  };

  const handleFunctionCall = (item) => {
    const callId = item.call_id;
    if (typeof callId !== "string" || callId.length === 0) {
      console.error("Ignoring GPT-Live function call without a call_id.");
      return;
    }

    if (!allowedTools.has(item.name)) {
      sendToolOutputToLive(
        callId,
        JSON.stringify({ ok: false, error: "This tool is not available." })
      );
      return;
    }

    if (
      apartmentSession
      && !apartmentSession.evaluationStarted
      && item.name !== "start_evaluation"
    ) {
      sendToolOutputToLive(
        callId,
        toolError("The evaluation has not started. Wait for the exact start phrase.")
      );
      return;
    }

    if (typeof item.arguments !== "string" || item.arguments.length > maxToolArgumentLength) {
      sendToolOutputToLive(
        callId,
        JSON.stringify({ ok: false, error: "The tool arguments are invalid or too large." })
      );
      return;
    }

    sendToolOutputToLive(
      callId,
      executeApartmentTool(item.name, item.arguments, apartmentSession)
    );
  };

  try {
    liveSocket = new WebSocket(openAiUrl, {
      headers: {
        Authorization: `Bearer ${process.env.OPENAI_API_KEY}`
      }
    });
  } catch (error) {
    console.error("Could not create OpenAI WebSocket:", error);
    sendToUnity({ type: "relay.error", error: "Could not create OpenAI connection." });
    closeBoth(1011, "OpenAI connection failed");
    return;
  }

  liveSocket.on("open", () => {
    liveSocket.send(
      JSON.stringify({
        type: "session.start",
        session: {
          model,
          instructions: apartmentSession
            ? `${instructions}\n\n${apartmentDelegationInstructions}\n\n${apartmentAnswerScope}`
            : instructions,
          audio: {
            format: { type: "audio/pcm", rate: 24000 },
            output: { voice }
          },
          delegation: {
            type: "responses",
            responses: {
              model: backendModel,
              reasoning: { effort: "low" },
              instructions: apartmentSession ? apartmentInstructions : defaultBackendInstructions,
              tools,
              tool_choice: "auto",
              parallel_tool_calls: false
            }
          }
        }
      })
    );
  });

  liveSocket.on("message", (data, isBinary) => {
    if (isBinary) return;

    const text = data.toString();
    try {
      const event = JSON.parse(text);
      if (event.type === "session.started" && !sessionStarted) {
        sessionStarted = true;
      }
      if (event.type === "response.event"
        && event.event?.type === "response.output_item.done"
        && event.event.item?.type === "function_call") {
        handleFunctionCall(event.event.item);
      }
      const maySendModelOutput =
        !apartmentSession || apartmentSession.openingScriptReady;
      const textCandidate =
        typeof event.delta === "string"
          ? event.delta
          : typeof event.text === "string"
            ? event.text
            : typeof event.transcript === "string"
              ? event.transcript
              : typeof event.part?.text === "string"
                ? event.part.text
                : null;
      const isTextDelta =
        typeof event.type === "string"
        && textCandidate !== null
        && /(text|transcript).*delta/i.test(event.type);
      if (isTextDelta) {
        if (maySendModelOutput) {
          transcriptWordBuffer += textCandidate;
          emitTranscriptWords(false);
        } else {
          transcriptWordBuffer = "";
        }
      }
      if (typeof event.type === "string"
        && /(text|transcript).*done/i.test(event.type)) {
        if (maySendModelOutput) {
          emitTranscriptWords(true);
        } else {
          transcriptWordBuffer = "";
        }
      }
      if (typeof event.type === "string"
        && /(?:session|response).*output.*(?:done|completed|finished)/i.test(event.type)) {
        if (maySendModelOutput) {
          emitTranscriptWords(true);
        } else {
          transcriptWordBuffer = "";
        }
      }
      if (event.type === "session.output_audio.done") {
        if (maySendModelOutput) {
          emitTranscriptWords(true);
        } else {
          transcriptWordBuffer = "";
        }
      }
      sendToUnity(event);
    } catch (error) {
      console.error("Ignoring invalid OpenAI event:", error);
    }
  });

  liveSocket.on("error", (error) => {
    console.error("OpenAI WebSocket error:", error.message);
    sendToUnity({ type: "relay.error", error: "OpenAI WebSocket error." });
  });

  liveSocket.on("close", (code, reason) => {
    if (!closed) {
      console.error(`OpenAI WebSocket closed (${code}): ${reason.toString()}`);
      sendToUnity({ type: "relay.error", error: "OpenAI connection closed." });
      closeBoth(1011, "OpenAI connection closed");
    }
  });

  unitySocket.on("message", (data, isBinary) => {
    if (isBinary || !liveSocket || liveSocket.readyState !== WebSocket.OPEN) return;

    let event;
    try {
      event = JSON.parse(data.toString());
    } catch {
      sendToUnity({ type: "relay.error", error: "Unity sent invalid JSON." });
      return;
    }

    if (event.type === "session.input_audio.append") {
      if (!sessionStarted || typeof event.audio !== "string") return;
      liveSocket.send(JSON.stringify({
        type: "session.input_audio.append",
        audio: event.audio
      }));
      return;
    }

    if (event.type === "session.output_audio.cleared") {
      liveSocket.send(JSON.stringify({
        type: "session.output_audio.cleared"
      }));
      return;
    }

  });

  unitySocket.on("close", () => closeBoth());
  unitySocket.on("error", (error) => {
    console.error("Unity WebSocket error:", error.message);
    closeBoth(1011, "Unity connection error");
  });
});

healthServer.listen(relayPort, relayHost, () => {
  console.log(`Agent Romeo relay listening on ws://${relayHost}:${relayPort}`);
  console.log(`GPT-Live model: ${model}`);
});

const shutdown = () => {
  clients.close();
  healthServer.close(() => process.exit(0));
};

process.on("SIGINT", shutdown);
process.on("SIGTERM", shutdown);
