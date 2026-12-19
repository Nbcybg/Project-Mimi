using System.Text.Json;
using System.Text.Json.Nodes;
using Mimi.Core.Protocol;

namespace Mimi.Core.Hub;

/// <summary>A tab of a management page: one or more lists, one under the other.</summary>
public sealed record PageTab(string Key, string Label, string Lead, IReadOnlyList<EntityDef> Lists);

/// <summary>
/// Every management list of the web client (Agent, Hub's ten tabs, Workflow, Overseer, Settings), as
/// definitions the generic screens run. Labels and hints follow the web page (app.js and feature-*.js);
/// the frames are protocol.ts ClientMessage, the replies its ServerMessage.
/// </summary>
public static class Catalog
{
    private static string F(string type, params (string Key, JsonNode? Value)[] fields) => ClientFrames.Json(type, J.O(fields));

    private static JsonNode? N(string text) => JsonValue.Create(text);

    private static JsonNode? Node(JsonElement json) => json.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(json.GetRawText());

    private static JsonArray Arr(IEnumerable<string> items) => new(items.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());

    private static string When(string iso) => DateTimeOffset.TryParse(iso, out var at) ? at.ToLocalTime().ToString("d MMM yy HH:mm", Loc.Culture) : "";

    private static readonly PerLanguage<IReadOnlyList<(string, string)>> wordsReasoning = new(() =>
        [("", Loc.T("manage.provider_default")), ("none", Loc.T("manage.none_no_thinking_fastest")), ("minimal", "minimal"), ("low", "low"), ("medium", "medium"), ("high", "high"), ("xhigh", "xhigh"), ("max", Loc.T("manage.max_full_thinking_slowest"))]);
    private static IReadOnlyList<(string, string)> Reasoning => wordsReasoning.Value;

    private static readonly IReadOnlyList<(string, string)> Risks = [("read", "read"), ("write", "write"), ("shell", "shell"), ("delete", "delete"), ("network", "network")];

    // ---------- Agent ----------

    // "ชื่อที่แสดง" กับ "ชื่อภายใน" (slug) ไม่อยู่ในลิสต์นี้: ManagePage.Agent.AgentNames เป็นผู้วาด (งาน 4) —
    // ชื่อที่แสดงรับได้ทุกภาษา ส่วนชื่อภายในอ่านอย่างเดียว สร้างให้จากชื่อที่แสดง จะได้ไม่มีสองช่องแก้ค่าเดียวกัน
    private static readonly PerLanguage<IReadOnlyList<FieldSpec>> wordsAgentFields = new(() =>
    [
        new("description", Loc.T("manage.short_description")),
        new("intro", Loc.T("manage.introduction_card_seen_by_other_agents"), FieldKind.Multiline),
        new("systemPrompt", Loc.T("manage.personality_and_instructions_system"), FieldKind.Multiline,
            Loc.T("manage.available_variables_user_details_from")),
        new("models.model", Loc.T("manage.main_model_core_answers_everything"), FieldKind.Choice, Loc.T("manage.empty_use_the_default_model_from"), OptionsFrom: "models"),
        new("models.small_model", Loc.T("manage.small_model_summaries_memory_background"), FieldKind.Choice, OptionsFrom: "models"),
        new("models.vision_model", Loc.T("manage.reader_for_images_pdf_video_text"), FieldKind.Choice, OptionsFrom: "models"),
        new("models.transcript_model", Loc.T("manage.transcriber_for_audio_text"), FieldKind.Choice, OptionsFrom: "models"),
        new("models.web_model", Loc.T("manage.web_model_digest_reader"), FieldKind.Choice, Loc.T("manage.web_model_hint"), OptionsFrom: "models"),
        new("models.image_model", Loc.T("manage.image_generation_generate_image"), FieldKind.Choice, OptionsFrom: "models"),
        new("models.speech_model", Loc.T("manage.speech_generation_text_to_speech"), FieldKind.Choice, OptionsFrom: "models"),
        new("models.speech_voice", Loc.T("manage.speech_voice"), FieldKind.Choice, Loc.T("manage.speech_voice_hint"), OptionsFrom: "speech-voices"),
        new("models.video_model", Loc.T("manage.video_generation_generate_video"), FieldKind.Choice, OptionsFrom: "models"),
        new("browserProfile", Loc.T("manage.agents_browser"), FieldKind.Choice,
            Loc.T("manage.own_sign_ins_and_cookies_kept"),
            Options: [("own", Loc.T("manage.its_own")), ("shared", Loc.T("manage.shared_with_other_agents"))]),
        new("skills", Loc.T("manage.available_skills"), FieldKind.List, OptionsFrom: "skills"),
        new("canMessage", Loc.T("manage.can_send_messages_to_these_agents"), FieldKind.List, OptionsFrom: "agents"),
        new("budgets.maxRounds", Loc.T("manage.maximum_rounds_per_question"), FieldKind.Number),
        new("budgets.maxTokens", Loc.T("manage.maximum_tokens_per_question"), FieldKind.Number),
        new("character", Loc.T("manage.shown_as"), FieldKind.Choice, Options: [("sprite", Loc.T("manage.still_image_sprite")), ("vrm", Loc.T("manage.3d_model_vrm"))]),
        new("idleMotion", Loc.T("manage.idle_motion_mixamo_clip_name")),
    ]);
    public static IReadOnlyList<FieldSpec> AgentFields => wordsAgentFields.Value;

    private static readonly string[] AgentReadOnly = ["status", "avatar", "portrait", "sprites", "model", "motions"];

    private static readonly PerLanguage<EntityDef> wordsAgents = new(() => new(
        "agents", Loc.T("common.assistants"), Loc.T("manage.each_has_its_own_personality_model"),
        F("agents-list"), "agents",
        reply => reply.A("agents"),
        agent => agent.S("name"),
        agent => agent.S("displayName") is { Length: > 0 } shown ? $"{shown} ({agent.S("name")})" : agent.S("name"),
        agent => agent.S("description"),
        New: () => J.O(("name", N("")), ("displayName", N("")), ("description", N("")), ("systemPrompt", N("")), ("models", new JsonObject()),
            ("tools", new JsonArray()), ("canMessage", new JsonArray()), ("skills", new JsonArray()),
            ("budgets", J.O(("maxRounds", 12), ("maxTokens", 200000)))),
        Save: (agent, before) => F("agent-save", ("agent", agent.Without(AgentReadOnly)), ("renameFrom", before is not null ? N(before) : null)),
        Delete: agent => F("agent-delete", ("name", N(agent.S("name")))),
        Fields: AgentFields,
        Requests: ["agent-save", "agent-delete"],
        Actions:
        [
            new(Loc.T("manage.chat_with_this_agent"), (_, _) => null, View: "chat"),
            new(Loc.T("manage.3d_character_view_play_motions_idle"), (_, _) => null, View: "vrm", When: agent => agent.S("model").Length > 0),
            new(Loc.T("manage.upload_a_3d_model_vrm"), (_, _) => null, UploadPath: (agent, _) => $"/api/agent-model/{Uri.EscapeDataString(agent.S("name"))}", UploadFilter: ".vrm"),
            new(Loc.T("manage.delete_the_3d_model"), (_, _) => null, DeletePath: agent => $"/api/agent-model/{Uri.EscapeDataString(agent.S("name"))}", Confirm: Loc.T("manage.delete_the_3d_model_2"), When: agent => agent.S("model").Length > 0),
            new(Loc.T("manage.add_a_motion_mixamo_fbx"), (_, _) => null, Ask: [new("name", Loc.T("manage.motion_name"))],
                UploadPath: (agent, input) => $"/api/agent-motion/{Uri.EscapeDataString(agent.S("name"))}/{Uri.EscapeDataString(input.Str("name"))}", UploadFilter: ".fbx"),
            new(Loc.T("manage.scene_picture_gallery_search_add_several"), (_, _) => null, View: "gallery"),
        ]));
    public static EntityDef Agents => wordsAgents.Value;

    private static FieldSpec PresetName => new("name", Loc.T("manage.name_id_empty_use_the_suggested"));

    private static FieldSpec PresetModel => new("model", Loc.T("manage.main_model_empty_default_model"), FieldKind.Choice, OptionsFrom: "models");

    /// <summary>The setup wizard's starter agents (feature-setup.js): pick one and it becomes an ordinary agent.</summary>
    private static readonly PerLanguage<EntityDef> wordsAgentPresets = new(() => new(
        "agent-presets", Loc.T("manage.ready_made_assistants"), Loc.T("manage.personal_secretary_researcher_computer"),
        F("agent-presets"), "agent-presets",
        reply => reply.A("presets"),
        preset => preset.S("id"),
        preset => $"{preset.S("label")} — {preset.S("displayName")}",
        preset => preset.S("summary"),
        Fields: [new("description", Loc.T("common.description"), FieldKind.ReadOnly), new("summary", Loc.T("manage.what_it_can_and_cannot_do"), FieldKind.ReadOnly), new("tools", Loc.T("common.tools"), FieldKind.ReadOnly), new("systemPrompt", Loc.T("manage.personality_and_instructions"), FieldKind.ReadOnly)],
        Requests: ["agent-save"],
        Actions:
        [
            new(Loc.T("manage.create_an_agent_from_this"), (preset, input) => PresetSave(preset, input),
                Ask: [PresetName, PresetModel],
                When: preset => PresetAgents.Needs(preset).Length == 0),
            // coder และ pc-helper ต้องเลือกโฟลเดอร์ตอนสร้าง เซิร์ฟเวอร์ไม่บันทึกถ้าไม่มี
            new(Loc.T("manage.create_an_agent_from_this_choose"), (preset, input) => PresetSave(preset, input),
                Ask: [PresetName, new("workingFolder", PresetAgents.FolderLabel), PresetModel],
                When: preset => PresetAgents.Needs(preset).Length > 0),
        ]));
    public static EntityDef AgentPresets => wordsAgentPresets.Value;

    private static string PresetSave(JsonElement preset, JsonObject input) => F("agent-save", ("agent", PresetAgents.View(
        preset,
        input.Str("name") is { Length: > 0 } name ? name : preset.S("name"),
        preset.S("displayName"),
        input.Str("model"),
        input.Str("workingFolder"))));

    // ---------- Hub ----------

    private static readonly PerLanguage<EntityDef> wordsPresets = new(() => new(
        "presets", Loc.T("manage.model_stack"), Loc.T("manage.named_model_sampling_settings_sets_that"),
        F("settings-get"), "settings",
        reply => reply.A("settings.presets"),
        preset => preset.S("name"),
        preset => preset.S("name"),
        // Only the knobs this preset actually sets (no chip for a default): temp/top-p/top-k/max/reasoning.
        preset => J.Join([preset.S("model"), preset.S("temperature") is { Length: > 0 } temperature ? $"temp {temperature}" : "", preset.S("topP") is { Length: > 0 } topP ? $"top-p {topP}" : "", preset.S("topK") is { Length: > 0 } topK ? $"top-k {topK}" : "", preset.S("maxOutputTokens") is { Length: > 0 } max ? $"max {max}" : "", preset.S("reasoning") is { Length: > 0 } reasoning ? $"reasoning {reasoning}" : ""], " · "),
        New: () => J.O(("name", N("")), ("model", N(""))),
        Save: (preset, before) => F("preset-save", ("preset", preset), ("renameFrom", before is not null ? N(before) : null)),
        Delete: preset => F("preset-delete", ("name", N(preset.S("name")))),
        Fields:
        [
            new("name", Loc.T("common.preset_name")),
            new("model", Loc.T("manage.model"), FieldKind.Choice, OptionsFrom: "models-only"),
        ],
        Requests: ["preset-save", "preset-delete"],
        // The row tile is the preset model's family mark (a DeepSeek preset shows the whale).
        Logo: preset => ProviderLogos.FamilyForModel(preset.S("model"))));
    public static EntityDef Presets => wordsPresets.Value;

    /// <summary>
    /// ช่อง preset ที่คนเริ่มต้นไม่ต้องเห็น (งาน 6 ของแอป Windows): จำนวน token ที่ตอบ ค่าลงโทษ และความคิดก่อนตอบ
    /// วาดเป็นฟอร์มย่อยหลัง "ขั้นสูง" ของ PresetExtras — ค่าที่เก็บเหมือนเดิมทุกช่อง แค่พับไว้
    /// </summary>
    private static readonly PerLanguage<IReadOnlyList<FieldSpec>> wordsPresetAdvancedFields = new(() =>
    [
        new("maxOutputTokens", Loc.T("manage.maximum_reply_tokens"), FieldKind.Number),
        new("minTokens", Loc.T("manage.minimum_reply_tokens"), FieldKind.Number),
        new("presencePenalty", "presence penalty", FieldKind.Number),
        new("frequencyPenalty", "frequency penalty", FieldKind.Number),
        new("repetitionPenalty", "repetition penalty", FieldKind.Number),
        new("reasoning", Loc.T("manage.thinking_before_replying_reasoning"), FieldKind.Choice, Options: Reasoning),
    ]);
    public static IReadOnlyList<FieldSpec> PresetAdvancedFields => wordsPresetAdvancedFields.Value;

    private static readonly PerLanguage<EntityDef> wordsSkills = new(() => new(
        "skills", "Skill", Loc.T("manage.how_to_guides_for_specific_jobs"),
        F("skills-list"), "skills",
        reply => reply.A("skills"),
        skill => skill.S("name"),
        skill => skill.B("builtin") ? Loc.T("manage.built_in", ("name", skill.S("name"))) : skill.S("name"),
        skill => J.Join([
            skill.B("builtinUpdate") ? Loc.T("manage.the_app_has_a_newer_version") : "",
            skill.S("mcpServer") is { Length: > 0 } server ? Loc.T("manage.from_mcp_cannot_be_edited_here", ("server", server)) : "",
            skill.S("version") is { Length: > 0 } version ? $"v{version}" : "",
            skill.S("revision") is { Length: > 0 } revision ? Loc.T("manage.history_version_s", ("revision", revision)) : "",
            skill.S("model") is { Length: > 0 } model ? Loc.T("manage.model_2", ("model", model)) : "", skill.A("files").Count() is int files and > 0 ? Loc.T("manage.attached_file_s", ("files", files)) : "", skill.S("description"), skill.A("tools").Count() > 0 ? $"{skill.A("tools").Count()} tools" : ""], " · "),
        New: () => J.O(("name", N("")), ("description", N("")), ("model", N("")), ("tools", new JsonArray()), ("body", N("")), ("examples", new JsonArray())),
        Save: (skill, before) => F("skill-save", ("skill", skill.Without("builtin", "files", "version", "revision", "mcpServer", "builtinUpdate")), ("renameFrom", before is not null ? N(before) : null)),
        Delete: skill => F("skill-delete", ("name", N(skill.S("name")))),
        // A built-in skill is removed from agents, not deleted; editing it makes a user copy.
        CanDelete: skill => !skill.B("builtin"),
        Fields:
        [
            new("name", Loc.T("manage.skill_name")),
            new("description", Loc.T("manage.when_to_use_it_the_agent"), FieldKind.Multiline),
            new("model", Loc.T("manage.run_with_its_own_model"), FieldKind.Choice, Loc.T("manage.empty_the_agent_follows_the_guide"), OptionsFrom: "models"),
            new("tools", Loc.T("manage.tools_the_skill_may_use"), FieldKind.List, Loc.T("manage.only_used_when_the_skill_runs"), OptionsFrom: "tools"),
            new("body", Loc.T("manage.guide_markdown"), FieldKind.Multiline),
            new("examples", Loc.T("manage.example_requests_one_per_line_the"), FieldKind.List),
        ],
        Actions:
        [
            new(Loc.T("manage.try_this_skill_opens_a_chat"),
                (skill, input) => F("skill-try", ("name", N(skill.S("name"))), ("agent", input["agent"]?.DeepClone()), ("example", input.Str("example") is { Length: > 0 } example ? N(example) : null)),
                Ask:
                [
                    new("agent", Loc.T("manage.agent_to_try_with_the_skill"), FieldKind.Choice, OptionsFrom: "agents"),
                    new("example", Loc.T("manage.request_empty_the_skills_first_example")),
                ],
                Reply: "skill-try"),
            new(Loc.T("manage.version_history"), (skill, _) => F("skill-history", ("name", N(skill.S("name")))), Reply: "skill-history",
                When: skill => skill.S("revision").Length > 0),
            new(Loc.T("manage.restore_an_earlier_version"), (skill, input) => F("skill-restore", ("name", N(skill.S("name"))), ("revision", input["revision"]?.DeepClone())),
                Ask: [new("revision", Loc.T("manage.version_number_see_version_history"), FieldKind.Number)], Reply: "skill-history",
                Confirm: Loc.T("manage.replace_the_skill_with_this_version"), When: skill => skill.S("revision").Length > 0),
            new(Loc.T("manage.use_the_newer_built_in_version"), (skill, _) => F("skill-builtin-update", ("name", N(skill.S("name")))),
                Confirm: Loc.T("manage.use_the_built_in_version_instead"), When: skill => skill.B("builtinUpdate")),
            new(Loc.T("manage.keep_my_version_hide_the_new"), (skill, _) => F("skill-builtin-update", ("name", N(skill.S("name"))), ("keep", JsonValue.Create(true))),
                When: skill => skill.B("builtinUpdate")),
            // A skill that bundles files (the Anthropic folder format) exports as its folder, zip and all.
            new(Loc.T("manage.export_zip"), (_, _) => null, DownloadPath: skill => ($"/api/skill-archive/{Uri.EscapeDataString(skill.S("name"))}", $"{skill.S("name")}.zip"),
                When: skill => skill.A("files").Count() > 0 && skill.S("mcpServer").Length == 0),
        ],
        Requests: ["skill-save", "skill-delete", "skill-try", "skill-history", "skill-restore", "skill-builtin-update"]));
    public static EntityDef Skills => wordsSkills.Value;

    /// <summary>Skills the MCP servers offer. Nothing is used before the person approves it, and any change ends the approval.</summary>
    private static readonly PerLanguage<EntityDef> wordsMcpSkills = new(() => new(
        "mcp-skills", Loc.T("manage.skills_from_mcp"),
        Loc.T("manage.skills_that_mcp_servers_declare_add"),
        F("mcp-skills-list"), "mcp-skills",
        reply => reply.A("skills"),
        skill => skill.S("id"),
        skill => $"{McpSkillState(skill.S("state"))} {skill.S("name")}",
        skill => J.Join([skill.S("serverTitle"), skill.S("problem"), Loc.T("manage.file_s", ("fileCount", skill.S("fileCount"))), skill.S("description")], " · "),
        Fields:
        [
            new("description", Loc.T("manage.description_from_the_server"), FieldKind.ReadOnly),
            new("uri", Loc.T("manage.address"), FieldKind.ReadOnly),
            new("state", Loc.T("common.status"), FieldKind.ReadOnly),
            new("problem", Loc.T("manage.note"), FieldKind.ReadOnly),
            new("changes", Loc.T("manage.changed_since_approval"), FieldKind.ReadOnly),
            new("files", Loc.T("manage.files_sizes_in_bytes"), FieldKind.ReadOnly),
            new("requestedTools", Loc.T("manage.tools_the_skill_asks_for_mimi"), FieldKind.ReadOnly),
            new("untrusted", Loc.T("manage.treated_as_outside_content_not_usable"), FieldKind.ReadOnly),
        ],
        Requests: ["mcp-skill-approve", "mcp-skill-revoke"],
        Actions:
        [
            // The manifest is the one on this screen: a list that changed meanwhile is refused, not approved unseen.
            new(Loc.T("manage.approve_for_use"), (skill, _) => F("mcp-skill-approve", ("server", N(skill.S("server"))), ("uri", N(skill.S("uri"))), ("manifest", N(skill.S("manifest")))),
                Confirm: Loc.T("manage.approve_this_skill_its_instructions_come"),
                When: skill => skill.S("state") is "available" or "changed"),
            new(Loc.T("manage.revoke_approval_also_removes_it_from"), (skill, _) => F("mcp-skill-revoke", ("server", N(skill.S("server"))), ("uri", N(skill.S("uri")))),
                Confirm: Loc.T("manage.revoke_approval_of_this_skill"),
                When: skill => skill.S("state") is "approved" or "changed" or "unavailable"),
        ]));
    public static EntityDef McpSkills => wordsMcpSkills.Value;

    /// <summary>Telegram, Slack and Teams as places to talk to a chat. A link is claimed with a one-time code, in a private conversation. Teams has no transport yet (hosted/billing decision pending).</summary>
    private static readonly PerLanguage<EntityDef> wordsChannels = new(() => new(
        "channels", Loc.T("manage.external_chat_channels"),
        Loc.T("manage.talk_to_an_agent_over_telegram"),
        F("channels-list"), "channels",
        reply => reply.A("links"),
        link => link.S("id"),
        link => $"{ChannelName(link.S("kind"))} → {link.S("chatTitle")}",
        link => J.Join([ChannelState(link.S("state")), link.S("externalLabel"), link.S("error") is { Length: > 0 } error ? Loc.T("manage.error", ("error", error)) : ""], " · "),
        Delete: link => F("channel-delete", ("id", JsonValue.Create(link.At("id").GetInt32()))),
        Fields:
        [
            new("kind", Loc.T("manage.service"), FieldKind.ReadOnly), new("chatTitle", Loc.T("manage.chat_in_mimi"), FieldKind.ReadOnly), new("state", Loc.T("common.status"), FieldKind.ReadOnly),
            new("externalLabel", Loc.T("manage.linked_person"), FieldKind.ReadOnly), new("tokenSecret", Loc.T("manage.bot_token_secret_name"), FieldKind.ReadOnly),
            new("appSecret", Loc.T("manage.app_token_secret_name_slack"), FieldKind.ReadOnly), new("error", Loc.T("common.error"), FieldKind.ReadOnly),
        ],
        Requests: ["channel-create", "channel-code", "channel-update", "channel-delete"],
        Actions:
        [
            new(Loc.T("manage.connect_telegram"), (_, input) => F("channel-create", ("kind", N("telegram")), ("agent", input["agent"]?.DeepClone()), ("tokenSecret", N(input.Str("tokenSecret")))),
                Ask: [new("agent", Loc.T("manage.agent_to_talk_to"), FieldKind.Choice, OptionsFrom: "agents"), new("tokenSecret", Loc.T("manage.bot_token_secret_name_empty_telegram"))],
                Reply: "channel-pairing", ForItem: false),
            new(Loc.T("manage.connect_slack_socket_mode"), (_, input) => F("channel-create", ("kind", N("slack")), ("agent", input["agent"]?.DeepClone()), ("tokenSecret", N(input.Str("tokenSecret"))), ("appSecret", N(input.Str("appSecret")))),
                Ask: [new("agent", Loc.T("manage.agent_to_talk_to"), FieldKind.Choice, OptionsFrom: "agents"), new("tokenSecret", Loc.T("manage.secret_name_of_the_xoxb_bot")), new("appSecret", Loc.T("manage.secret_name_of_the_xapp_app"))],
                Reply: "channel-pairing", ForItem: false),
            new(Loc.T("manage.connect_teams_pending"), (_, input) => F("channel-create", ("kind", N("teams")), ("agent", input["agent"]?.DeepClone()), ("tokenSecret", N(input.Str("tokenSecret")))),
                Ask: [new("agent", Loc.T("manage.agent_to_talk_to"), FieldKind.Choice, OptionsFrom: "agents"), new("tokenSecret", Loc.T("manage.bot_token_secret_name_empty_telegram"))],
                Reply: "channel-pairing", ForItem: false),
            new(Loc.T("manage.new_code_unlinks_the_current_person"), (link, _) => F("channel-code", ("id", JsonValue.Create(link.At("id").GetInt32()))), Reply: "channel-pairing",
                Confirm: Loc.T("manage.create_a_new_code_the_linked")),
            new(Loc.T("manage.turn_the_channel_off_for_now"), (link, _) => F("channel-update", ("id", JsonValue.Create(link.At("id").GetInt32())), ("enabled", JsonValue.Create(false))),
                When: link => link.S("state") != "off"),
            new(Loc.T("manage.turn_the_channel_on"), (link, _) => F("channel-update", ("id", JsonValue.Create(link.At("id").GetInt32())), ("enabled", JsonValue.Create(true))),
                When: link => link.S("state") == "off"),
        ]));
    public static EntityDef Channels => wordsChannels.Value;

    private static string TeamStatus(string status) => status switch
    {
        "todo" => Loc.T("team.status_todo"),
        "running" => Loc.T("team.status_running"),
        "awaiting_peer" => Loc.T("team.status_awaiting_peer"),
        "objected" => Loc.T("team.status_objected"),
        "awaiting_user" => Loc.T("team.status_awaiting_user"),
        "paused" => Loc.T("team.status_paused"),
        "done" => Loc.T("team.status_done"),
        "failed" => Loc.T("team.status_failed"),
        "cancelled" => Loc.T("team.status_cancelled"),
        _ => status,
    };

    private static readonly PerLanguage<EntityDef> wordsTeam = new(() => new(
        "team", Loc.T("manage.team_work_board"), Loc.T("manage.work_handed_between_assistants"),
        F("team-board"), "team-board",
        reply => reply.A("tasks"),
        task => task.At("id").GetRawText(),
        task => task.S("title") is { Length: > 0 } title ? title : Loc.T("team.title"),
        task => $"{task.S("owner")} → {task.S("assignee")} · {TeamStatus(task.S("status"))}",
        Fields:
        [
            new("title", Loc.T("team.title"), FieldKind.ReadOnly),
            new("owner", Loc.T("team.owner"), FieldKind.ReadOnly),
            new("assignee", Loc.T("team.assignee"), FieldKind.ReadOnly),
            new("status", Loc.T("chat.status_session"), FieldKind.ReadOnly),
            new("result", Loc.T("team.result"), FieldKind.ReadOnly),
            new("evidence", Loc.T("team.evidence"), FieldKind.Multiline),
            new("tokens", Loc.T("team.tokens"), FieldKind.ReadOnly),
        ],
        Actions:
        [
            new(Loc.T("team.pause"), (task, _) => F("team-action", ("taskId", JsonValue.Create(task.At("id").GetInt32())), ("action", N("pause"))),
                When: task => task.S("status") is "todo" or "running" or "awaiting_peer"),
            new(Loc.T("team.resume"), (task, _) => F("team-action", ("taskId", JsonValue.Create(task.At("id").GetInt32())), ("action", N("resume"))),
                When: task => task.S("status") is "objected" or "awaiting_user" or "paused"),
            new(Loc.T("team.cancel"), (task, _) => F("team-action", ("taskId", JsonValue.Create(task.At("id").GetInt32())), ("action", N("cancel"))),
                Confirm: Loc.T("team.cancel_confirm"),
                When: task => task.S("status") is not ("done" or "cancelled" or "failed")),
            new(Loc.T("team.reassign"), (task, input) => F("team-action", ("taskId", JsonValue.Create(task.At("id").GetInt32())), ("action", N("reassign")), ("assignee", input["assignee"]?.DeepClone())),
                Ask: [new("assignee", Loc.T("team.new_assignee"), FieldKind.Choice, OptionsFrom: "agents")]),
        ],
        Requests: ["team-action"],
        ReloadOn: ["team-task"]));
    public static EntityDef Team => wordsTeam.Value;

    private static string ChannelName(string kind) => kind switch { "slack" => "Slack", "teams" => "Teams", _ => "Telegram" };

    private static string ChannelState(string state) => state switch
    {
        "linked" => Loc.T("manage.linked"),
        "pairing" => Loc.T("manage.waiting_for_the_code"),
        "expired" => Loc.T("manage.code_expired_create_a_new_one"),
        "off" => Loc.T("manage.off"),
        _ => state,
    };

    private static string McpSkillState(string state) => state switch
    {
        "approved" => "●",
        "changed" => Loc.T("manage.needs_approval_again"),
        "blocked" => "✕",
        "unavailable" => "!",
        _ => "○",
    };

    private static readonly PerLanguage<EntityDef> wordsTools = new(() => new(
        "tools", Loc.T("manage.all_tools"), Loc.T("manage.everything_agents_can_call_and_workflows"),
        F("tools-list"), "tools",
        reply => reply.A("tools"),
        tool => tool.S("name"),
        tool => tool.S("name"),
        tool => J.Join([tool.S("risk"), tool.S("target") == "pc" ? Loc.T("manage.on_this_computer_pc") : "", tool.S("familyLabel"), tool.S("mcp") is { Length: > 0 } mcp ? $"MCP {mcp}" : "", tool.S("description")], " · "),
        Fields: [new("name", Loc.T("common.name"), FieldKind.ReadOnly), new("description", Loc.T("common.description"), FieldKind.ReadOnly), new("risk", Loc.T("manage.risk"), FieldKind.ReadOnly), new("target", Loc.T("manage.runs_on"), FieldKind.ReadOnly), new("settings", Loc.T("manage.settings_preset"), FieldKind.ReadOnly), new("presets", "preset", FieldKind.ReadOnly)]));
    public static EntityDef Tools => wordsTools.Value;

    private static readonly PerLanguage<EntityDef> wordsToolPresets = new(() => new(
        "tool-presets", Loc.T("manage.tool_presets"), Loc.T("manage.preconfigured_tools_such_as_an_account"),
        null, "tools",
        reply => reply.A("presets"),
        preset => preset.S("name"),
        preset => preset.S("label") is { Length: > 0 } label ? $"{label} ({preset.S("name")})" : preset.S("name"),
        preset => $"{preset.S("tool")} · {preset.S("description")}",
        New: () => J.O(("name", N("")), ("tool", N("")), ("label", N("")), ("description", N("")), ("settings", new JsonObject())),
        Save: (preset, before) => F("tool-preset-save", ("preset", preset), ("renameFrom", before is not null ? N(before) : null)),
        Delete: preset => F("tool-preset-delete", ("name", N(preset.S("name")))),
        Fields:
        [
            new("name", Loc.T("common.preset_name")),
            new("tool", Loc.T("common.tool"), FieldKind.Choice, OptionsFrom: "tools"),
            new("label", Loc.T("common.display_name")),
            new("description", Loc.T("common.description"), FieldKind.Multiline),
            new("settings", Loc.T("manage.this_tools_settings"), FieldKind.Dynamic, Expand: ServerFields.PresetSettings),
        ],
        Requests: ["tool-preset-save", "tool-preset-delete"]));
    public static EntityDef ToolPresets => wordsToolPresets.Value;

    private static readonly PerLanguage<EntityDef> wordsCustomTools = new(() => new(
        "custom-tools", Loc.T("manage.custom_tools"), Loc.T("manage.http_requests_code_or_shell_commands"),
        null, "tools",
        reply => reply.A("custom"),
        tool => tool.S("name"),
        tool => tool.S("name"),
        tool => $"{tool.S("kind")} · {tool.S("description")}",
        New: () => J.O(("name", N("")), ("description", N("")), ("kind", N("http")), ("params", new JsonArray()), ("settings", new JsonArray()),
            ("config", J.O(("method", N("GET")), ("url", N(""))))),
        Save: (tool, before) => F("tool-save", ("tool", tool), ("renameFrom", before is not null ? N(before) : null)),
        Delete: tool => F("tool-delete", ("name", N(tool.S("name")))),
        Fields:
        [
            new("name", Loc.T("manage.tool_name_a_z")),
            new("description", Loc.T("manage.when_the_agent_uses_it"), FieldKind.Multiline),
            new("kind", Loc.T("manage.kind"), FieldKind.Choice, Options: [("http", "HTTP request"), ("code", Loc.T("manage.javascript_code")), ("shell", Loc.T("manage.shell_command"))]),
            new("params", Loc.T("manage.parameters_the_agent_sends"), FieldKind.Json, "[{\"key\":\"q\",\"type\":\"string\",\"description\":\"…\",\"required\":true}]"),
            new("settings", Loc.T("manage.settings_preset"), FieldKind.Json),
            new("config", Loc.T("manage.action_url_method_headers_body_code"), FieldKind.Json),
        ],
        Requests: ["tool-save", "tool-delete"]));
    public static EntityDef CustomTools => wordsCustomTools.Value;

    private static readonly PerLanguage<EntityDef> wordsMcpServers = new(() => new(
        "mcp", "MCP server", Loc.T("manage.tools_from_mcp_servers_stdio_streamable"),
        null, "tools",
        reply => reply.A("mcp"),
        server => server.S("name"),
        server => server.S("title") is { Length: > 0 } title ? $"{title} ({server.S("name")})" : server.S("name"),
        server => J.Join([server.B("enabled") ? Loc.T("common.on") : Loc.T("common.off"), server.S("transport"), Loc.T("manage.tool_s", ("count", server.A("tools").Count())), server.S("error") is { Length: > 0 } error ? Loc.T("manage.error", ("error", error)) : ""], " · "),
        New: () => J.O(("name", N("")), ("enabled", true), ("transport", N("stdio")), ("command", N("")), ("args", new JsonArray())),
        Save: (server, before) => F("mcp-save", ("server", server.Without("tools", "checkedAt", "latencyMs", "error")), ("renameFrom", before is not null ? N(before) : null)),
        Delete: server => F("mcp-delete", ("name", N(server.S("name")))),
        Fields:
        [
            new("name", Loc.T("manage.name_a_z")),
            new("title", Loc.T("common.display_name")),
            new("enabled", Loc.T("manage.enabled"), FieldKind.Bool),
            new("transport", Loc.T("manage.connection_type"), FieldKind.Choice, Options: [("stdio", Loc.T("manage.stdio_run_a_program")), ("http", "Streamable HTTP"), ("sse", "HTTP + SSE")]),
            new("command", Loc.T("manage.command_stdio")),
            new("args", Loc.T("manage.arguments_one_per_line"), FieldKind.List),
            new("cwd", Loc.T("manage.working_directory")),
            new("env", Loc.T("manage.environment_variables_json"), FieldKind.Json),
            new("url", "URL (http / sse)"),
            new("headers", "header (JSON)", FieldKind.Json),
            new("risk", Loc.T("manage.tool_risk"), FieldKind.Choice, Options: Risks),
            new("untrusted", Loc.T("manage.results_are_untrusted_guards_against"), FieldKind.Bool),
            new("runsOn", Loc.T("manage.runs_on_2"), FieldKind.Choice, Options: [("core", Loc.T("manage.server_core")), ("pc", Loc.T("manage.this_computer_pc_agent"))]),
        ],
        Requests: ["mcp-save", "mcp-delete", "mcp-refresh"],
        Actions: [new(Loc.T("manage.check_reload_tools"), (server, _) => F("mcp-refresh", ("name", N(server.S("name")))))]));
    public static EntityDef McpServers => wordsMcpServers.Value;

    private static readonly PerLanguage<EntityDef> wordsImportedConnectors = new(() => new(
        "connectors", "Connector", Loc.T("manage.connected_services_built_in_or_imported"),
        null, "tools",
        reply => reply.A("connectors"),
        connector => connector.S("key"),
        connector => connector.S("label") is { Length: > 0 } label ? label : connector.S("key"),
        connector => J.Join([connector.S("category"), connector.S("imported") == "true" ? Loc.T("manage.imported") : "", $"{connector.A("operations").Count()} operation"], " · "),
        Delete: connector => F("connector-import-delete", ("key", N(connector.S("key")))),
        Fields: [new("key", "key", FieldKind.ReadOnly), new("label", Loc.T("common.name"), FieldKind.ReadOnly), new("description", Loc.T("common.description"), FieldKind.ReadOnly), new("operations", "operation", FieldKind.ReadOnly)],
        Requests: ["connector-import-delete", "connector-import-preview", "connector-import-save"],
        Actions:
        [
            new(Loc.T("manage.check_an_openapi_file_not_saved"), (_, input) => F("connector-import-preview", ("source", input["source"]?.DeepClone()), ("key", input["key"]?.DeepClone()), ("label", input["label"]?.DeepClone())),
                Ask: [new("key", Loc.T("manage.key_optional")), new("label", Loc.T("manage.name_optional"))], Reply: "connector-import-report", ForItem: false, PickFile: ".json"),
            new(Loc.T("manage.import_openapi"), (_, input) => F("connector-import-save", ("source", input["source"]?.DeepClone()), ("key", input["key"]?.DeepClone()), ("label", input["label"]?.DeepClone()), ("replace", input["replace"]?.DeepClone())),
                Ask: [new("key", Loc.T("manage.key_optional")), new("label", Loc.T("manage.name_optional")), new("replace", Loc.T("manage.overwrite_the_existing_one_with_the"), FieldKind.Bool)],
                Reply: "connector-import-report", ForItem: false, PickFile: ".json"),
        ]));
    public static EntityDef ImportedConnectors => wordsImportedConnectors.Value;

    private static readonly PerLanguage<IReadOnlyList<FieldSpec>> wordsTriggerFields = new(() =>
    [
        new("kind", Loc.T("manage.kind"), FieldKind.Choice, Options: [("reminder", Loc.T("manage.reminder_sends_a_message")), ("agent_task", Loc.T("manage.agent_task_the_agent_follows_the"))]),
        new("title", Loc.T("common.name")),
        new("text", Loc.T("manage.reminder_text_instruction_to_the_agent"), FieldKind.Multiline),
        new("agent", "agent", FieldKind.Choice, OptionsFrom: "agents"),
        new("fireAt", Loc.T("manage.time_once"), Hint: Loc.T("manage.e_g_2026_11_04t09_00")),
        new("cron", Loc.T("manage.repeat_cron"), Hint: Loc.T("manage.e_g_0_9_1_5")),
        new("repeat", Loc.T("manage.repeat"), FieldKind.Bool),
        new("webhook", Loc.T("manage.start_when_a_webhook_is_called"), FieldKind.Bool),
    ]);
    public static IReadOnlyList<FieldSpec> TriggerFields => wordsTriggerFields.Value;

    private static readonly PerLanguage<EntityDef> wordsTriggers = new(() => new(
        "triggers", "Trigger", Loc.T("manage.things_that_start_work_by_themselves"),
        F("triggers-list"), "triggers",
        reply => reply.A("triggers").Where(trigger => trigger.S("status") != "cancelled"),
        trigger => trigger.S("id"),
        trigger => $"{(trigger.S("kind") == "agent_task" ? "🤖" : "⏰")} {trigger.S("title")}",
        trigger => J.Join([
            trigger.S("status") == "active" ? Loc.T("manage.active") : trigger.S("status") == "fired" ? Loc.T("manage.done") : trigger.S("status"),
            trigger.S("cron") is { Length: > 0 } cron ? $"cron {cron}" : "",
            trigger.S("webhook") is { Length: > 0 } hook ? $"webhook {hook}" : "",
            trigger.S("nextFireAt") is { Length: > 0 } next ? Loc.T("manage.next", ("time", When(next))) : "",
            trigger.S("agent"),
            trigger.S("workflow") is { Length: > 0 } flow ? Loc.T("manage.of_workflow", ("flow", flow)) : "",
        ], " · "),
        New: () => J.O(("kind", N("reminder")), ("title", N("")), ("text", N("")), ("repeat", false)),
        Save: (trigger, before) => before is null
            ? F("trigger-create", ("trigger", Pick(trigger, "kind", "title", "text", "agent", "repeat", "fireAt", "cron", "webhook")))
            : F("trigger-update", ("id", long.Parse(before)), ("patch", Pick(trigger, "title", "text", "agent", "repeat", "fireAt", "cron"))),
        Delete: trigger => F("trigger-delete", ("id", trigger.At("id").GetInt64())),
        Fields: [.. TriggerFields, new("nextFireAt", Loc.T("manage.next_run"), FieldKind.ReadOnly), new("lastFiredAt", Loc.T("manage.last_run"), FieldKind.ReadOnly), new("lastResult", Loc.T("manage.last_result"), FieldKind.ReadOnly)],
        Requests: ["trigger-create", "trigger-update", "trigger-delete", "trigger-run", "trigger-cancel"],
        Actions:
        [
            new(Loc.T("manage.run_now"), (trigger, _) => F("trigger-run", ("id", trigger.At("id").GetInt64()))),
            new(Loc.T("common.cancel"), (trigger, _) => F("trigger-cancel", ("id", trigger.At("id").GetInt64())), Confirm: Loc.T("manage.cancel_this_trigger"), When: trigger => trigger.S("status") == "active"),
        ]));
    public static EntityDef Triggers => wordsTriggers.Value;

    /// <summary>Only these fields of an edited item, empty strings and nulls left out.</summary>
    private static JsonObject Pick(JsonObject item, params string[] keys)
    {
        var picked = new JsonObject();
        foreach (var key in keys)
        {
            if (item[key] is not { } value) continue;
            if (value is JsonValue text && text.TryGetValue<string>(out var s) && s.Length == 0) continue;
            picked[key] = value.DeepClone();
        }
        return picked;
    }

    private static readonly PerLanguage<EntityDef> wordsTriggerPool = new(() => new(
        "trigger-pool", Loc.T("manage.trigger_types_for_workflows"), Loc.T("manage.built_in_types_and_your_own"),
        F("workflows-list"), "workflows",
        reply => reply.A("pool"),
        entry => entry.S("name"),
        entry => entry.S("label") is { Length: > 0 } label ? label : entry.S("name"),
        entry => J.Join([entry.S("kind"), entry.B("builtin") ? Loc.T("manage.built_in_2") : "", entry.S("description")], " · "),
        New: () => J.O(("name", N("")), ("label", N("")), ("description", N("")), ("kind", N("poll")), ("builtin", false), ("fields", new JsonArray()), ("sample", new JsonObject())),
        Save: (entry, _) => F("trigger-pool-save", ("entry", entry)),
        Delete: entry => F("trigger-pool-delete", ("name", N(entry.S("name")))),
        Fields:
        [
            new("name", Loc.T("manage.name_a_z")),
            new("label", Loc.T("common.display_name")),
            new("description", Loc.T("common.description"), FieldKind.Multiline),
            new("kind", Loc.T("manage.kind"), FieldKind.Choice, Options: [("poll", Loc.T("manage.poll_check_a_url_periodically")), ("manual", "manual"), ("schedule", "schedule"), ("webhook", "webhook"), ("mail", "mail"), ("calendar", "calendar"), ("chat", "chat"), ("telegram", "telegram"), ("tool", "tool")]),
            new("fields", Loc.T("manage.configurable_fields_json"), FieldKind.Json),
            new("sample", Loc.T("manage.sample_data_json"), FieldKind.Json),
        ],
        Requests: ["trigger-pool-save", "trigger-pool-delete"]));
    public static EntityDef TriggerPool => wordsTriggerPool.Value;

    private static readonly PerLanguage<EntityDef> wordsOAuthAccounts = new(() => new(
        "oauth", Loc.T("manage.google_microsoft_accounts"), Loc.T("manage.each_account_has_its_own_oauth"),
        F("oauth-accounts"), "oauth-accounts",
        reply => reply.A("accounts"),
        account => account.S("id"),
        account => $"{(account.S("service") == "google" ? "Google" : "Microsoft")}: {account.S("name")}",
        account => J.Join([account.B("connected") ? Loc.T("manage.connected") : Loc.T("manage.not_connected"), account.B("default") ? Loc.T("manage.default") : "", account.S("clientId")], " · "),
        New: () => J.O(("service", N("google")), ("name", N("")), ("clientId", N("")), ("clientSecret", N(""))),
        Save: (account, before) => F("oauth-account-save", ("id", before is null ? null : N(before)),
            ("account", Pick(account, "service", "name", "clientId", "clientSecret", "tenant"))),
        Delete: account => F("oauth-account-remove", ("id", N(account.S("id")))),
        Fields:
        [
            new("service", Loc.T("manage.service"), FieldKind.Choice, Options: [("google", "Google"), ("microsoft", "Microsoft")]),
            new("name", Loc.T("manage.account_name")),
            new("clientId", "Client ID"),
            new("clientSecret", "Client secret", FieldKind.Secret, Loc.T("manage.empty_keep_the_current_one")),
            new("tenant", "Tenant (Microsoft)", Hint: Loc.T("manage.empty_common")),
        ],
        Requests: ["oauth-account-save", "oauth-account-remove", "oauth-account-default", "oauth-account-connect"],
        Actions:
        [
            new(Loc.T("manage.connect_sign_in_in_the_browser"), (account, _) => F("oauth-account-connect", ("id", N(account.S("id")))), Reply: "oauth-auth-url"),
            new(Loc.T("manage.set_as_default"), (account, _) => F("oauth-account-default", ("id", N(account.S("id")))), When: account => !account.B("default")),
        ]));
    public static EntityDef OAuthAccounts => wordsOAuthAccounts.Value;

    private static bool Mailbox(JsonObject account) => account.Str("kind") is "imap" or "pop3" or "";

    private static readonly PerLanguage<IReadOnlyList<(string, string)>> wordsMailSecurity = new(() => [("tls", Loc.T("manage.tls_ssl_recommended")), ("starttls", "STARTTLS"), ("none", Loc.T("manage.no_encryption_lan_only"))]);
    private static IReadOnlyList<(string, string)> MailSecurity => wordsMailSecurity.Value;

    /// <summary>The receiving server (MailIncomingSettings), as feature-mail.js lays it out.</summary>
    private static readonly PerLanguage<IReadOnlyList<FieldSpec>> wordsMailIncoming = new(() =>
    [
        new("protocol", Loc.T("manage.protocol"), FieldKind.Choice, Options: [("imap", "IMAP"), ("pop3", "POP3")]),
        new("host", Loc.T("manage.server_host"), Hint: Loc.T("manage.e_g_imap_gmail_com_outlook")),
        new("port", Loc.T("manage.port"), FieldKind.Number, Loc.T("manage.0_chosen_from_the_encryption_imap")),
        new("security", Loc.T("manage.encryption"), FieldKind.Choice, Options: MailSecurity),
        new("user", Loc.T("common.user_name"), Hint: Loc.T("manage.usually_the_full_email_address")),
        new("folder", Loc.T("manage.folder_imap"), Hint: Loc.T("manage.empty_inbox")),
        new("query", Loc.T("manage.search"), Hint: Loc.T("manage.imap_criteria_or_words_in_the")),
        new("unseenOnly", Loc.T("manage.unread_only"), FieldKind.Bool),
        new("sinceDays", Loc.T("manage.days_back"), FieldKind.Number, Loc.T("manage.0_no_limit")),
        new("maxMessages", Loc.T("manage.maximum_per_fetch"), FieldKind.Number, "1–100"),
        new("markRead", Loc.T("manage.mark_as_read_when_an_agent"), FieldKind.Bool),
        new("deleteAfterFetch", Loc.T("manage.delete_from_the_server_after_fetching"), FieldKind.Bool),
        new("pollMinutes", Loc.T("manage.check_for_new_mail_every_minutes"), FieldKind.Number, Loc.T("manage.0_use_the_global_value")),
        new("rejectUnauthorized", Loc.T("manage.verify_the_server_certificate"), FieldKind.Bool),
    ]);
    public static IReadOnlyList<FieldSpec> MailIncoming => wordsMailIncoming.Value;

    /// <summary>The sending server (MailOutgoingSettings).</summary>
    private static readonly PerLanguage<IReadOnlyList<FieldSpec>> wordsMailOutgoing = new(() =>
    [
        new("host", Loc.T("manage.smtp_server"), Hint: Loc.T("manage.e_g_smtp_gmail_com")),
        new("port", Loc.T("manage.port"), FieldKind.Number, Loc.T("manage.0_chosen_automatically_465_587_25")),
        new("security", Loc.T("manage.encryption"), FieldKind.Choice, Options: MailSecurity),
        new("user", Loc.T("manage.smtp_user_name"), Hint: Loc.T("manage.empty_same_as_incoming")),
        new("useIncomingPassword", Loc.T("manage.use_the_same_password_as_incoming"), FieldKind.Bool),
        new("fromEmail", Loc.T("manage.send_as_email")),
        new("fromName", Loc.T("manage.sender_name")),
        new("replyTo", Loc.T("manage.reply_to")),
        new("rejectUnauthorized", Loc.T("manage.verify_the_server_certificate"), FieldKind.Bool),
    ]);
    public static IReadOnlyList<FieldSpec> MailOutgoing => wordsMailOutgoing.Value;

    private static readonly PerLanguage<EntityDef> wordsMailAccounts = new(() => new(
        "mail", Loc.T("manage.mailboxes"), Loc.T("manage.gmail_outlook_or_imap_pop3_smtp"),
        F("mail-watch"), "mail-watch",
        reply => reply.A("accounts"),
        account => account.S("id"),
        account => account.S("name") is { Length: > 0 } name ? name : account.S("id"),
        account => J.Join([account.S("kind"), account.S("email"), account.B("connected") ? Loc.T("manage.connected") : Loc.T("manage.incomplete"), account.B("default") ? Loc.T("manage.default") : ""], " · "),
        New: () => J.O(("id", N("")), ("kind", N("imap")), ("name", N("")), ("email", N("")),
            ("incoming", J.O(("protocol", N("imap")), ("host", N("")), ("port", 0), ("security", N("tls")), ("rejectUnauthorized", true), ("user", N("")), ("folder", N("INBOX")))),
            ("outgoing", J.O(("host", N("")), ("port", 0), ("security", N("tls")), ("rejectUnauthorized", true), ("useIncomingPassword", true), ("fromEmail", N(""))))),
        Save: (account, _) =>
        {
            var password = account.Str("password");
            var smtp = account.Str("smtpPassword");
            return F("mail-watch-save", ("account", account.Without("password", "smtpPassword", "hasPassword", "hasOutgoingPassword", "connected", "createdAt", "lastCheckedAt")),
                ("password", password.Length > 0 ? N(password) : null), ("smtpPassword", smtp.Length > 0 ? N(smtp) : null));
        },
        Delete: account => F("mail-watch-delete", ("id", N(account.S("id")))),
        Fields:
        [
            new("id", "id (a-z)"),
            new("kind", Loc.T("manage.kind"), FieldKind.Choice, Options: [("imap", "IMAP"), ("pop3", "POP3"), ("google", Loc.T("manage.gmail_google_account")), ("microsoft", Loc.T("manage.outlook_microsoft_account"))]),
            new("name", Loc.T("common.name")),
            new("email", Loc.T("manage.email")),
            new("query", Loc.T("manage.search_for_watched_mail_gmail_outlook"), Hint: Loc.T("manage.e_g_is_unread_or_from"), ShowWhen: item => !Mailbox(item)),
            new("incoming", Loc.T("manage.incoming_receive_mail"), FieldKind.Group, Loc.T("manage.server_used_to_read_mail_see"), Children: MailIncoming, ShowWhen: Mailbox),
            new("password", Loc.T("manage.incoming_password"), FieldKind.Secret, Loc.T("manage.empty_keep_the_current_one_gmail"), ShowWhen: Mailbox),
            new("outgoing", Loc.T("manage.outgoing_send_mail_over_smtp"), FieldKind.Group, Loc.T("manage.without_a_host_this_account_cannot"), Children: MailOutgoing, ShowWhen: Mailbox),
            new("smtpPassword", Loc.T("manage.smtp_password_if_different_from_incoming"), FieldKind.Secret, ShowWhen: Mailbox),
            new("default", Loc.T("manage.default_sending_account"), FieldKind.Bool, ShowWhen: Mailbox),
        ],
        Requests: ["mail-watch-save", "mail-watch-delete", "mail-account-test", "mail-watch-check"],
        Actions:
        [
            new(Loc.T("manage.test_the_connection"), (account, _) => F("mail-account-test", ("id", N(account.S("id")))), Reply: "mail-watch"),
            new(Loc.T("manage.check_for_new_mail_now"), (_, _) => F("mail-watch-check"), Reply: "mail-watch", ForItem: false),
        ]));
    public static EntityDef MailAccounts => wordsMailAccounts.Value;

    private static readonly PerLanguage<EntityDef> wordsConnections = new(() => new(
        "connections", Loc.T("manage.connections_to_other_services"), Loc.T("manage.connector_api_keys_bot_tokens_pats"),
        F("connector-connections"), "connector-connections",
        reply => reply.A("connections"),
        connection => connection.S("id"),
        connection => $"{connection.S("connector")}: {connection.S("name")}",
        connection => J.Join([connection.S("authKind"), connection.B("connected") ? Loc.T("manage.connected") : Loc.T("manage.not_connected"), connection.B("default") ? Loc.T("manage.default") : ""], " · "),
        New: () => J.O(("connector", N("")), ("name", N("")), ("fields", new JsonObject()), ("default", true)),
        Save: (connection, before) => F("connector-connection-save", ("id", before is null ? null : N(before)),
            ("connection", Pick(connection, "connector", "name", "fields", "default", "oauth"))),
        Delete: connection => F("connector-connection-remove", ("id", N(connection.S("id")))),
        Fields:
        [
            new("connector", "connector", FieldKind.Choice, OptionsFrom: "connectors"),
            new("name", Loc.T("manage.connection_name")),
            new("fields", Loc.T("manage.required_values"), FieldKind.Dynamic, Loc.T("manage.old_values_are_not_shown_empty"), Expand: ServerFields.ConnectionFields),
            new("default", Loc.T("manage.use_as_this_connectors_default"), FieldKind.Bool),
        ],
        Requests: ["connector-connection-save", "connector-connection-remove", "connector-connection-default", "connector-connection-connect"],
        Actions:
        [
            new(Loc.T("manage.connect_oauth2"), (connection, _) => F("connector-connection-connect", ("id", N(connection.S("id")))), Reply: "connector-auth-url", When: connection => connection.S("authKind") == "oauth2"),
            new(Loc.T("manage.set_as_default"), (connection, _) => F("connector-connection-default", ("id", N(connection.S("id")))), When: connection => !connection.B("default")),
        ]));
    public static EntityDef Connections => wordsConnections.Value;

    private static readonly PerLanguage<EntityDef> wordsCalendar = new(() => new(
        "calendar", Loc.T("manage.calendar_instant_sync"), Loc.T("manage.google_outlook_notify_when_the_calendar"),
        F("calendar-sync"), "calendar-sync",
        reply => reply.At("calendar") is { ValueKind: JsonValueKind.Object } calendar ? [calendar] : [],
        _ => "calendar",
        _ => Loc.T("manage.sync_status"),
        calendar => calendar.GetRawText().Length > 160 ? calendar.GetRawText()[..160] + "…" : calendar.GetRawText(),
        Fields: [new("", Loc.T("common.status"), FieldKind.ReadOnly)],
        Actions:
        [
            new(Loc.T("manage.sync_now"), (_, _) => F("calendar-sync-now"), Reply: "calendar-sync", ForItem: false),
            new(Loc.T("manage.a_google_accounts_calendars"), (_, input) => F("calendar-calendars", ("account", input["account"]?.DeepClone())), Ask: [new("account", Loc.T("manage.account_id"))], Reply: "calendar-calendars", ForItem: false),
            new(Loc.T("manage.choose_calendars_to_watch"), (_, input) => F("calendar-set", ("account", input["account"]?.DeepClone()), ("calendarId", input["calendarId"]?.DeepClone())),
                Ask: [new("account", Loc.T("manage.account_id")), new("calendarId", Loc.T("manage.calendar_id_microsoft_every_calendar"))], Reply: "calendar-sync", ForItem: false),
        ],
        Single: true));
    public static EntityDef Calendar => wordsCalendar.Value;

    private static readonly PerLanguage<EntityDef> wordsToolKeys = new(() => new(
        "tool-keys", Loc.T("manage.search_tool_keys"), Loc.T("manage.tool_keys_serper_brave_openweather"),
        F("settings-get"), "settings",
        reply => reply.At("settings.toolKeys") is { ValueKind: JsonValueKind.Object } keys ? [keys] : [],
        _ => "keys",
        _ => Loc.T("manage.tool_keys"),
        keys => $"Serper {(keys.B("serper") ? "✓" : "—")} · Brave {(keys.B("brave") ? "✓" : "—")} · OpenWeather {(keys.B("openweather") ? "✓" : "—")}",
        Save: (keys, _) =>
        {
            var values = new JsonObject();
            if (keys.Str("SERPER_API_KEY") is { Length: > 0 } serper) values["SERPER_API_KEY"] = serper == "-" ? "" : serper;
            if (keys.Str("BRAVE_API_KEY") is { Length: > 0 } brave) values["BRAVE_API_KEY"] = brave == "-" ? "" : brave;
            if (keys.Str("OPENWEATHER_API_KEY") is { Length: > 0 } weather) values["OPENWEATHER_API_KEY"] = weather == "-" ? "" : weather;
            if (keys.Str("searchBackend") is { Length: > 0 } backend) values["MIMI_SEARCH_BACKEND"] = backend == "auto" ? "" : backend;
            return F("settings-save", ("keys", values));
        },
        Fields:
        [
            new("SERPER_API_KEY", "Serper API key", FieldKind.Secret, Loc.T("manage.empty_unchanged_enter_to_remove")),
            new("BRAVE_API_KEY", "Brave Search API key", FieldKind.Secret, Loc.T("manage.empty_unchanged_enter_to_remove")),
            new("OPENWEATHER_API_KEY", "OpenWeather API key", FieldKind.Secret, Loc.T("manage.empty_unchanged_enter_to_remove")),
            new("searchBackend", Loc.T("manage.web_search_backend"), FieldKind.Choice, Options:
            [
                ("auto", "Auto (Serper → Brave → DuckDuckGo)"),
                ("serper", "Serper"),
                ("brave", "Brave"),
                ("duckduckgo", "DuckDuckGo"),
            ]),
        ],
        Requests: ["settings-save"],
        Single: true));
    public static EntityDef ToolKeys => wordsToolKeys.Value;

    private static readonly PerLanguage<EntityDef> wordsSecrets = new(() => new(
        "secrets", Loc.T("manage.secrets"), Loc.T("manage.api_keys_tokens_that_tools_refer"),
        F("secrets-list"), "secrets",
        reply => reply.A("names"),
        name => name.GetString() ?? "",
        name => name.GetString() ?? "",
        _ => Loc.T("manage.has_a_value"),
        New: () => J.O(("name", N("")), ("value", N(""))),
        Save: (secret, before) => F("secrets-save", ("values", J.O((before ?? secret.Str("name"), N(secret.Str("value")))))),
        Delete: name => F("secrets-save", ("values", J.O((name.GetString() ?? "", N(""))))),
        Fields: [new("name", Loc.T("manage.name_e_g_slack_token")), new("value", Loc.T("common.value"), FieldKind.Secret, Loc.T("manage.the_current_value_is_not_shown"))],
        Requests: ["secrets-save"]));
    public static EntityDef Secrets => wordsSecrets.Value;

    private static readonly PerLanguage<EntityDef> wordsKnowledge = new(() => new(
        "knowledge", Loc.T("manage.knowledge"), Loc.T("manage.documents_agents_can_search_for_answers"),
        F("knowledge-list"), "knowledge",
        reply => reply.A("collections"),
        collection => collection.S("name"),
        collection => collection.S("title") is { Length: > 0 } title ? title : collection.S("name"),
        collection => Loc.T("manage.document_s_chunk_s_embedded", ("documents", collection.S("documents")), ("chunks", collection.S("chunks")), ("embedded", collection.S("embedded")), ("model", (collection.S("embeddingModel") is { Length: > 0 } model ? $" ({model})" : ""))),
        New: () => J.O(("name", N("")), ("title", N("")), ("description", N("")), ("embeddingModel", null), ("agents", new JsonArray())),
        Save: (collection, _) => F("knowledge-save", ("collection", Pick(collection, "name", "title", "description", "embeddingModel", "agents"))),
        Delete: collection => F("knowledge-delete", ("name", N(collection.S("name")))),
        Fields:
        [
            new("name", "id (a-z)"),
            new("title", Loc.T("common.name")),
            new("description", Loc.T("common.description"), FieldKind.Multiline),
            new("embeddingModel", Loc.T("manage.embedding_model"), Hint: Loc.T("manage.empty_keyword_search_only")),
            new("agents", Loc.T("manage.agents_that_may_use_it"), FieldKind.List, Loc.T("manage.empty_all"), OptionsFrom: "agents"),
        ],
        Requests: ["knowledge-save", "knowledge-delete", "knowledge-add", "knowledge-remove-document", "knowledge-search", "knowledge-embed"],
        Actions:
        [
            new(Loc.T("manage.documents_in_this_collection"), (collection, _) => F("knowledge-documents", ("collection", N(collection.S("name")))), Reply: "knowledge-documents"),
            new(Loc.T("manage.add_text"), (collection, input) => F("knowledge-add", ("collection", N(collection.S("name"))), ("title", input["title"]?.DeepClone()), ("text", input["text"]?.DeepClone())),
                Ask: [new("title", Loc.T("manage.document_name")), new("text", Loc.T("manage.content"), FieldKind.Multiline)], Reply: "knowledge-added"),
            new(Loc.T("manage.add_from_url"), (collection, input) => F("knowledge-add", ("collection", N(collection.S("name"))), ("url", input["url"]?.DeepClone()), ("title", input["title"]?.DeepClone())),
                Ask: [new("url", "URL"), new("title", Loc.T("manage.document_name_optional"))], Reply: "knowledge-added"),
            new(Loc.T("manage.add_a_file_from_an_allowed"), (collection, input) => F("knowledge-add", ("collection", N(collection.S("name"))), ("path", input["path"]?.DeepClone())),
                Ask: [new("path", Loc.T("manage.file_path_on_the_computer_running"))], Reply: "knowledge-added"),
            new(Loc.T("manage.upload_a_file_to_the_collection"), (collection, input) => input.Str("attachmentId") is { Length: > 0 } id
                    ? F("knowledge-add", ("collection", N(collection.S("name"))), ("attachmentId", N(id)), ("title", input["title"]?.DeepClone()))
                    : null,
                Ask: [new("title", Loc.T("manage.document_name_optional"))], Reply: "knowledge-added", UploadPath: (_, _) => "/api/upload?name=", UploadFilter: "*"),
            new(Loc.T("manage.delete_a_document"), (collection, input) => F("knowledge-remove-document", ("collection", N(collection.S("name"))), ("id", input["id"]?.DeepClone())),
                Ask: [new("id", Loc.T("manage.document_number"), FieldKind.Number)], Reply: "knowledge-documents"),
            new(Loc.T("manage.search_the_collection"), (collection, input) => F("knowledge-search", ("query", input["query"]?.DeepClone()), ("collection", N(collection.S("name")))),
                Ask: [new("query", Loc.T("manage.search"))], Reply: "knowledge-results"),
            new(Loc.T("manage.create_missing_vectors_embed"), (collection, _) => F("knowledge-embed", ("collection", N(collection.S("name")))), Reply: "knowledge-embedded"),
        ]));
    public static EntityDef Knowledge => wordsKnowledge.Value;

    private static readonly PerLanguage<EntityDef> wordsWardrobe = new(() => new(
        "wardrobe", Loc.T("manage.wardrobe"), Loc.T("manage.outfits_the_character_can_change_into"),
        F("wardrobe-list"), "wardrobe",
        reply => reply.A("outfits"),
        outfit => outfit.S("id"),
        outfit => outfit.S("name") is { Length: > 0 } name ? name : outfit.S("id"),
        outfit => J.Join([outfit.S("description"), outfit.S("image").Length > 0 ? Loc.T("manage.has_a_picture") : "", outfit.S("model").Length > 0 ? Loc.T("manage.has_a_3d_model") : ""], " · "),
        New: () => J.O(("id", N("")), ("name", N("")), ("description", N(""))),
        Save: (outfit, before) => F("wardrobe-save", ("outfit", Pick(outfit, "id", "name", "description")), ("renameFrom", before is not null ? N(before) : null)),
        Delete: outfit => F("wardrobe-delete", ("id", N(outfit.S("id")))),
        Fields: [new("id", "id (a-z)"), new("name", Loc.T("manage.outfit_name")), new("description", Loc.T("manage.description_the_agent_uses_it_to"), FieldKind.Multiline)],
        Requests: ["wardrobe-save", "wardrobe-delete"],
        ReloadOn: [],
        Actions:
        [
            new(Loc.T("manage.upload_an_outfit_picture"), (_, _) => null, UploadPath: (outfit, _) => $"/api/wardrobe-image/{Uri.EscapeDataString(outfit.S("id"))}", UploadFilter: "image"),
            new(Loc.T("manage.delete_the_outfit_picture"), (_, _) => null, DeletePath: outfit => $"/api/wardrobe-image/{Uri.EscapeDataString(outfit.S("id"))}", Confirm: Loc.T("manage.delete_this_outfits_picture"), When: outfit => outfit.S("image").Length > 0),
            new(Loc.T("manage.upload_the_outfits_3d_model_vrm"), (_, _) => null, UploadPath: (outfit, _) => $"/api/wardrobe-model/{Uri.EscapeDataString(outfit.S("id"))}", UploadFilter: ".vrm"),
            new(Loc.T("manage.delete_the_outfits_3d_model"), (_, _) => null, DeletePath: outfit => $"/api/wardrobe-model/{Uri.EscapeDataString(outfit.S("id"))}", Confirm: Loc.T("manage.delete_this_outfits_model"), When: outfit => outfit.S("model").Length > 0),
        ]));
    public static EntityDef Wardrobe => wordsWardrobe.Value;

    private static readonly PerLanguage<EntityDef> wordsBackgrounds = new(() => new(
        "backgrounds", Loc.T("manage.backgrounds"), Loc.T("manage.chat_background_pictures_keywords_pick_a"),
        F("backgrounds-list"), "backgrounds",
        reply => reply.A("items"),
        background => background.S("id"),
        background => background.S("name") is { Length: > 0 } name ? name : background.S("id"),
        background => J.Join([string.Join(", ", background.Strings("keywords")), background.S("image").Length > 0 ? Loc.T("manage.has_a_picture") : Loc.T("common.no_picture_yet")], " · "),
        New: () => J.O(("id", N("")), ("name", N("")), ("keywords", new JsonArray())),
        Save: (background, before) => F("background-save", ("background", Pick(background, "id", "name", "keywords")), ("renameFrom", before is not null ? N(before) : null)),
        Delete: background => F("background-delete", ("id", N(background.S("id")))),
        Fields: [new("id", "id (a-z)"), new("name", Loc.T("manage.background_name")), new("keywords", Loc.T("manage.keywords_one_per_line"), FieldKind.List)],
        Requests: ["background-save", "background-delete", "background-select"],
        Actions:
        [
            new(Loc.T("manage.upload_a_background_picture"), (_, _) => null, UploadPath: (background, _) => $"/api/background-image/{Uri.EscapeDataString(background.S("id"))}", UploadFilter: "image"),
            new(Loc.T("manage.delete_the_background_picture"), (_, _) => null, DeletePath: background => $"/api/background-image/{Uri.EscapeDataString(background.S("id"))}", Confirm: Loc.T("manage.delete_this_backgrounds_picture"), When: background => background.S("image").Length > 0),
            new(Loc.T("manage.use_as_the_whole_apps_background"), (background, _) => F("background-select", ("choice", N(background.S("id"))))),
            new(Loc.T("manage.use_as_an_agents_background"), (background, input) => F("background-select", ("agent", input["agent"]?.DeepClone()), ("choice", N(background.S("id")))),
                Ask: [new("agent", "agent", FieldKind.Choice, OptionsFrom: "agents")]),
            new(Loc.T("manage.choose_backgrounds_automatically_whole"), (_, _) => F("background-select", ("choice", N("auto"))), ForItem: false),
        ]));
    public static EntityDef Backgrounds => wordsBackgrounds.Value;

    /// <summary>
    /// ชีวิตของ hook (docs/plugins.md 9): ไฟล์ user/hooks.json ทั้งไฟล์เป็นการ์ดต่อรายการ —
    /// ส่งเฉพาะช่องที่ชนิดนั้นใช้ และตัดช่องว่างออก (core ตรวจ schema แบบ strict)
    /// </summary>
    private static readonly PerLanguage<EntityDef> wordsHooks = new(() => new(
        "hooks", Loc.T("manage.hooks"), Loc.T("manage.hooks_lead"),
        F("hooks-list"), "hooks",
        reply => reply.ValueKind == JsonValueKind.Object ? [reply] : [],
        _ => "hooks",
        _ => Loc.T("manage.hooks"),
        Save: (item, _) => SaveHooks(item),
        Fields:
        [
            new("hooks", Loc.T("manage.hook_list"), FieldKind.Rows, Hint: Loc.T("manage.hook_list_hint"),
                NewRow: _ => J.O(("name", N("")), ("event", N("PreToolUse")), ("type", N("shell")),
                    ("command", N("")), ("enabled", JsonValue.Create(true))),
                Children:
                [
                    new("name", Loc.T("manage.hook_name")),
                    new("event", Loc.T("manage.hook_event"), FieldKind.Choice,
                        Options: [("PreToolUse", "PreToolUse"), ("PostToolUse", "PostToolUse"), ("SessionStart", "SessionStart"), ("TurnEnd", "TurnEnd")]),
                    new("matcher", Loc.T("manage.hook_matcher"), Hint: Loc.T("manage.hook_matcher_hint"),
                        ShowWhen: hook => hook.Str("event") is "PreToolUse" or "PostToolUse"),
                    new("type", Loc.T("manage.hook_type"), FieldKind.Choice,
                        Options: [("shell", "shell"), ("http", "http"), ("mcp", "mcp")]),
                    new("enabled", Loc.T("manage.enabled"), FieldKind.Bool),
                    new("command", Loc.T("manage.hook_command"), Hint: Loc.T("manage.hook_command_hint"),
                        ShowWhen: hook => hook.Str("type") == "shell"),
                    new("url", Loc.T("manage.hook_url"), Hint: Loc.T("manage.hook_url_hint"), Placeholder: "https://…",
                        ShowWhen: hook => hook.Str("type") == "http"),
                    new("method", Loc.T("manage.hook_method"), FieldKind.Choice,
                        Options: [("GET", "GET"), ("POST", "POST"), ("PUT", "PUT"), ("PATCH", "PATCH"), ("DELETE", "DELETE"), ("HEAD", "HEAD")],
                        ShowWhen: hook => hook.Str("type") == "http"),
                    new("headers", Loc.T("manage.hook_headers"), FieldKind.KeyValue, Hint: Loc.T("manage.hook_headers_hint"),
                        ShowWhen: hook => hook.Str("type") == "http"),
                    new("body", Loc.T("manage.hook_body"), FieldKind.Multiline, Hint: Loc.T("manage.hook_body_hint"),
                        ShowWhen: hook => hook.Str("type") == "http"),
                    new("tool", Loc.T("manage.hook_tool"), Hint: Loc.T("manage.hook_tool_hint"),
                        ShowWhen: hook => hook.Str("type") == "mcp"),
                    new("input", Loc.T("manage.hook_input"), FieldKind.KeyValue, Hint: Loc.T("manage.hook_input_hint"),
                        ShowWhen: hook => hook.Str("type") == "mcp"),
                    new("timeoutMs", Loc.T("manage.hook_timeout_ms"), FieldKind.Number, Hint: Loc.T("manage.hook_timeout_hint")),
                ]),
        ],
        Requests: ["hooks-save", "hooks-list"],
        ReplyNote: reply => reply.S("broken"),
        Single: true));
    public static EntityDef Hooks => wordsHooks.Value;

    /// <summary>แถวของ hook ที่สะอาดพอให้ core รับ: ตัดช่องว่าง/ช่องที่ไม่ใช้ของชนิดนั้นออก</summary>
    private static string SaveHooks(JsonObject item)
    {
        var hooks = new JsonArray();
        foreach (var entry in item["hooks"] as JsonArray ?? [])
        {
            if (entry is not JsonObject hook) continue;
            var type = hook.Str("type") is { Length: > 0 } kind ? kind : "shell";
            var clean = new JsonObject
            {
                ["event"] = N(hook.Str("event") is { Length: > 0 } value ? value : "PreToolUse"),
                ["type"] = N(type),
                ["enabled"] = JsonValue.Create(hook["enabled"] is JsonValue on && on.TryGetValue<bool>(out var enabled) ? enabled : true),
            };
            if (hook.Str("name") is { Length: > 0 } name) clean["name"] = name;
            if ((clean.Str("event") is "PreToolUse" or "PostToolUse") && hook.Str("matcher") is { Length: > 0 } matcher) clean["matcher"] = matcher;
            if (hook["timeoutMs"] is JsonValue timeout && timeout.TryGetValue<long>(out var ms) && ms >= 100) clean["timeoutMs"] = ms;
            switch (type)
            {
                case "shell":
                    if (hook.Str("command") is { Length: > 0 } command) clean["command"] = command;
                    break;
                case "http":
                    if (hook.Str("url") is { Length: > 0 } url) clean["url"] = url;
                    if (hook.Str("method") is { Length: > 0 } method) clean["method"] = method;
                    if (hook["headers"] is JsonObject { Count: > 0 } headers) clean["headers"] = headers.DeepClone();
                    if (hook.Str("body") is { Length: > 0 } body) clean["body"] = body;
                    break;
                case "mcp":
                    if (hook.Str("tool") is { Length: > 0 } tool) clean["tool"] = tool;
                    if (hook["input"] is JsonObject { Count: > 0 } input) clean["input"] = input.DeepClone();
                    break;
            }
            hooks.Add(clean);
        }
        return F("hooks-save", ("hooks", hooks));
    }

    private static readonly PerLanguage<EntityDef> wordsPacks = new(() => new(
        "packs", Loc.T("manage.packs"), Loc.T("manage.ready_made_sets_agents_connectors"),
        F("packs-list"), "packs",
        // The catalog, with the installed record (when, what is missing) in place of its entry; installed packs not in it after.
        reply => reply.A("catalog").Select(pack => reply.A("installed").FirstOrDefault(installed => installed.S("id") == pack.S("id")) is { ValueKind: JsonValueKind.Object } installed ? installed : pack)
            .Concat(reply.A("installed").Where(installed => !reply.A("catalog").Any(entry => entry.S("id") == installed.S("id")))),
        pack => pack.S("id"),
        pack => pack.S("name"),
        pack => J.Join([pack.S("updateVersion") is { Length: > 0 } newer ? Loc.T("manage.version_available", ("newer", newer)) : "", pack.S("installedAt").Length > 0 ? Loc.T("common.installed") : "", pack.B("remote") ? Loc.T("manage.from_an_external_catalog") : "", pack.S("version"), pack.S("description")], " · "),
        Fields: [new("id", "id", FieldKind.ReadOnly), new("description", Loc.T("common.description"), FieldKind.ReadOnly), new("version", Loc.T("manage.version"), FieldKind.ReadOnly), new("changelog", Loc.T("manage.changes_in_each_version"), FieldKind.ReadOnly), new("examples", Loc.T("manage.example_requests"), FieldKind.ReadOnly), new("agents", "agent", FieldKind.ReadOnly), new("connectors", "connector", FieldKind.ReadOnly), new("workflows", "workflow", FieldKind.ReadOnly), new("credentials", Loc.T("common.extra_setup_needed"), FieldKind.ReadOnly)],
        Requests: ["pack-preview", "pack-install", "pack-remove-preview", "pack-remove", "pack-update-preview", "pack-update", "pack-try", "pack-catalog-refresh"],
        ReloadOn: ["pack-report", "pack-remove-report", "pack-update-report"],
        ReplyNote: reply => PackCatalogNote(reply.At("remote")),
        Actions:
        [
            new(Loc.T("manage.preview_before_installing"), (pack, _) => F("pack-preview", ("id", N(pack.S("id")))), Reply: "pack-report"),
            new(Loc.T("manage.install"), (pack, _) => F("pack-install", ("id", N(pack.S("id")))), Reply: "pack-report", Confirm: Loc.T("manage.install_this_pack_every_workflow_is")),
            new(Loc.T("manage.preview_before_removing"), (pack, _) => F("pack-remove-preview", ("id", N(pack.S("id")))), Reply: "pack-remove-report", When: pack => pack.S("installedAt").Length > 0),
            new(Loc.T("manage.uninstall"), (pack, _) => F("pack-remove", ("id", N(pack.S("id")))), Reply: "pack-remove-report", Confirm: Loc.T("manage.remove_this_pack_only_items_the"), When: pack => pack.S("installedAt").Length > 0),
            new(Loc.T("manage.install_from_a_pack_file_json"), (_, input) => F("pack-install", ("source", input["source"]?.DeepClone())), Reply: "pack-report", ForItem: false, PickFile: ".json"),
            new(Loc.T("manage.check_a_pack_file_json"), (_, input) => F("pack-preview", ("source", input["source"]?.DeepClone())), Reply: "pack-report", ForItem: false, PickFile: ".json"),
            // แพ็กจากลิงก์: core ดาวน์โหลดเอง (https เท่านั้น, ≤ 4 MB) แล้วตรวจ sha256 ให้ถ้าระบุมา
            new(Loc.T("manage.install_from_a_link_https"), (_, input) => PackFromLink("pack-install", input),
                Ask: PackLinkFields(), Reply: "pack-report", ForItem: false),
            new(Loc.T("manage.check_a_link_https"), (_, input) => PackFromLink("pack-preview", input),
                Ask: PackLinkFields(), Reply: "pack-report", ForItem: false),
            // The report comes first; applying it is a button on that report (it carries the digest of what was shown).
            new(Loc.T("manage.update_preview_the_changes_first"), (pack, _) => F("pack-update-preview", ("id", N(pack.S("id")))), Reply: "pack-update-report",
                When: pack => pack.S("updateVersion").Length > 0),
            new(Loc.T("manage.update_from_a_newer_pack_file"), (_, input) => F("pack-update-preview", ("source", input["source"]?.DeepClone())),
                Reply: "pack-update-report", ForItem: false, PickFile: ".json"),
            new(Loc.T("manage.update_from_a_link_https"), (_, input) => PackFromLink("pack-update-preview", input),
                Ask: PackLinkFields(), Reply: "pack-update-report", ForItem: false),
            new(Loc.T("manage.try_this_pack_opens_a_chat"), (pack, input) => F("pack-try", ("id", N(pack.S("id"))), ("example", input["example"]?.DeepClone())),
                Ask: [new("example", Loc.T("manage.example_number_empty_the_first"), FieldKind.Number)], Reply: "pack-try",
                When: pack => pack.S("installedAt").Length > 0 && pack.A("examples").Any()),
            new(Loc.T("manage.reload_the_external_catalog"), (_, _) => F("pack-catalog-refresh"), ForItem: false),
        ]));
    public static EntityDef Packs => wordsPacks.Value;

    /// <summary>What to say about the remote catalog: nothing when there is none or all is well and signed.</summary>
    public static string PackCatalogNote(JsonElement remote)
    {
        if (!remote.B("configured")) return "";
        var host = remote.S("host");
        if (remote.S("error") is { Length: > 0 } error) return Loc.T("manage.external_catalog", ("host", host), ("error", error));
        return remote.B("signed") ? Loc.T("manage.external_catalog_signature_valid_serial", ("host", host), ("serial", remote.S("serial"))) : Loc.T("manage.external_catalog_not_signed_set_mimi", ("host", host));
    }

    /// <summary>ลิงก์แพ็ก (https) กับ sha256 ถ้าระบุ — core เป็นผู้ดาวน์โหลดและตรวจเอง</summary>
    private static string PackFromLink(string type, JsonObject input) =>
        F(type, ("url", input["url"]?.DeepClone()), ("sha256", input.Str("sha256") is { Length: > 0 } hash ? N(hash) : null));

    /// <summary>ช่องของ action ที่ติดตั้ง/ตรวจแพ็กจากลิงก์ (URL + sha256 ไม่บังคับ)</summary>
    private static IReadOnlyList<FieldSpec> PackLinkFields() =>
    [
        new("url", Loc.T("manage.pack_link"), Hint: Loc.T("manage.pack_link_hint"), Placeholder: "https://…"),
        new("sha256", Loc.T("manage.pack_sha256"), Hint: Loc.T("manage.pack_sha256_hint")),
    ];

    /// <summary>The frame that applies a previewed update: the same release, with the digest that was shown.</summary>
    public static string? ApplyPackUpdate(string previewFrame, JsonElement report)    {
        if (!report.B("ok") || report.S("action") != "preview" || report.S("report.digest") is not { Length: > 0 } digest) return null;
        var frame = (JsonObject)JsonNode.Parse(previewFrame)!;
        frame["type"] = "pack-update";
        frame["digest"] = digest;
        frame.Remove("reqId");
        return frame.ToJsonString();
    }

    // ---------- Workflow ----------

    private static readonly PerLanguage<EntityDef> wordsWorkflows = new(() => new(
        "workflows", "Workflow", Loc.T("manage.multi_step_automations_for_agents_a"),
        F("workflows-list"), "workflows",
        reply => reply.A("workflows"),
        flow => $"{flow.S("agent")}/{flow.S("name")}",
        flow => $"{(flow.B("enabled") ? "●" : "○")} {(flow.S("title") is { Length: > 0 } title ? title : flow.S("name"))}",
        flow => J.Join([flow.S("agent"), $"{flow.A("nodes").Count()} node", flow.B("enabled") ? Loc.T("manage.on") : Loc.T("manage.off"), flow.S("webhook") is { Length: > 0 } hook ? $"webhook {hook}" : "", flow.S("description")], " · "),
        New: () => J.O(("name", N("")), ("agent", N("")), ("title", N("")), ("description", N("")), ("enabled", false),
            ("trigger", J.O(("type", N("manual")))), ("nodes", new JsonArray())),
        Save: (flow, before) => F("workflow-save", ("workflow", flow.Without("webhook")),
            ("renameFrom", before is not null ? N(before.Split('/')[^1]) : null)),
        Delete: flow => F("workflow-delete", ("agent", N(flow.S("agent"))), ("name", N(flow.S("name")))),
        Fields:
        [
            new("name", Loc.T("manage.file_name_a_z")),
            new("agent", Loc.T("common.belongs_to_agent"), FieldKind.Choice, OptionsFrom: "agents"),
            new("title", Loc.T("common.display_name")),
            new("description", Loc.T("common.description"), FieldKind.Multiline),
            new("enabled", Loc.T("manage.enabled"), FieldKind.Bool),
            new("trigger", "trigger (JSON)", FieldKind.Json, Loc.T("manage.e_g")),
            new("nodes", Loc.T("manage.all_nodes_json"), FieldKind.Json, "[{id, type, title, config, links}]"),
            new("vars", Loc.T("manage.variables_json"), FieldKind.Json),
            new("errorWorkflow", Loc.T("common.workflow_to_run_on_error")),
            new("notes", Loc.T("manage.notes_on_the_graph_json"), FieldKind.Json),
        ],
        Requests: ["workflow-save", "workflow-delete", "workflow-run", "workflow-runs", "workflow-run-get", "workflow-import-n8n", "workflow-import-make", "workflow-import-zapier"],
        Actions:
        [
            new(Loc.T("manage.view_the_graph_zoomable"), (_, _) => null, View: "graph"),
            new(Loc.T("manage.run_now_2"), (flow, input) => F("workflow-run", ("agent", N(flow.S("agent"))), ("name", N(flow.S("name"))), ("input", input["input"] is JsonObject data ? data.DeepClone() : null)),
                Ask: [new("input", Loc.T("manage.input_json_optional"), FieldKind.Json)], Reply: "workflow-result"),
            new(Loc.T("manage.turn_on_off"), (flow, _) => { var copy = flow.Obj().Without("webhook"); copy["enabled"] = !flow.B("enabled"); return F("workflow-save", ("workflow", copy), ("renameFrom", N(flow.S("name")))); }),
            new(Loc.T("common.run_history"), (flow, _) => F("workflow-runs", ("agent", N(flow.S("agent"))), ("name", N(flow.S("name")))), Reply: "workflow-runs"),
            new(Loc.T("manage.view_one_run"), (_, input) => F("workflow-run-get", ("id", input["id"]?.DeepClone())), Ask: [new("id", Loc.T("manage.run_number"), FieldKind.Number)], Reply: "workflow-run-record"),
            new(Loc.T("manage.re_run_from_a_node"), (flow, input) => F("workflow-run-from", ("agent", N(flow.S("agent"))), ("name", N(flow.S("name"))), ("nodeId", input["nodeId"]?.DeepClone()), ("runId", input["runId"]?.DeepClone())),
                Ask: [new("nodeId", Loc.T("manage.node_id")), new("runId", Loc.T("manage.original_run_number"), FieldKind.Number)], Reply: "workflow-result"),
            new(Loc.T("manage.import_from_n8n_make_zapier"), (_, input) => F($"workflow-import-{input.Str("source")}", ("agent", input["agent"]?.DeepClone()), ("json", input["json"]?.DeepClone()), ("save", input["save"]?.DeepClone() ?? false)),
                Ask:
                [
                    new("source", Loc.T("manage.from"), FieldKind.Choice, Options: [("n8n", "n8n"), ("make", "Make"), ("zapier", "Zapier")]),
                    new("agent", Loc.T("manage.for_agent"), FieldKind.Choice, OptionsFrom: "agents"),
                    new("save", Loc.T("manage.save_now_switched_off_unticked_see"), FieldKind.Bool),
                ], Reply: "workflow-import", ForItem: false, PickFile: ".json", PickInto: "json"),
        ]));
    public static EntityDef Workflows => wordsWorkflows.Value;

    // ---------- Overseer ----------

    private static readonly PerLanguage<EntityDef> wordsOverseer = new(() => new(
        "overseer", "AI Overseer", Loc.T("manage.the_built_in_setup_assistant_creates"),
        F("overseer-get"), "overseer",
        reply => reply.At("overseer") is { ValueKind: JsonValueKind.Object } overseer ? [overseer] : [],
        overseer => overseer.S("name"),
        overseer => overseer.S("displayName") is { Length: > 0 } shown ? shown : "AI Overseer",
        overseer => overseer.B("configured") ? Loc.T("manage.ready", ("model", overseer.S("model"))) : Loc.T("manage.no_model_chosen_yet_or_its"),
        Save: (overseer, _) => F("overseer-save", ("model", N(overseer.Str("model")))),
        Fields: [new("model", Loc.T("manage.overseer_model"), FieldKind.Choice, OptionsFrom: "models-only"), new("configured", Loc.T("manage.ready_2"), FieldKind.ReadOnly), new("providerConnected", Loc.T("manage.provider_connected"), FieldKind.ReadOnly)],
        Requests: ["overseer-save", "overseer-get"],
        Single: true));
    public static EntityDef Overseer => wordsOverseer.Value;

    // ---------- Settings ----------

    /// <summary>The catalog id a provider form item belongs to: the picked catalog entry, else the
    /// instance's stored canonical, else its own id. Drives the Azure/Bedrock-only fields.</summary>
    private static string ProviderCatalogOf(JsonObject item)
    {
        var catalog = item.Str("catalogId");
        if (catalog.Length > 0) return catalog.ToLowerInvariant();
        var canonical = item.Str("canonical");
        return (canonical.Length > 0 ? canonical : item.Str("id")).ToLowerInvariant();
    }

    private static bool IsAzureItem(JsonObject item)
    {
        var catalog = ProviderCatalogOf(item);
        return catalog == "azure" || catalog.StartsWith("azure-", StringComparison.Ordinal);
    }

    private static bool IsBedrockItem(JsonObject item)
    {
        var catalog = ProviderCatalogOf(item);
        return catalog == "amazon-bedrock" || catalog.StartsWith("amazon-bedrock-", StringComparison.Ordinal);
    }

    private static int ProviderCategoryRank(string category) => category switch
    {
        "apikey" => 0,
        "plan" => 1,
        "local" => 2,
        _ => 3,
    };

    private static string ProviderCategoryLabel(string category) => category switch
    {
        "apikey" => Loc.T("manage.category_api_key"),
        "plan" => Loc.T("manage.category_plan"),
        "local" => Loc.T("manage.category_local"),
        _ => "",
    };

    /// <summary>A provider list title that tells instances apart: a second key of the same
    /// catalog (canonical != id) shows its own id, e.g. "OpenAI (openai-2)", not a bare "OpenAI".</summary>
    private static string ProviderTitle(JsonElement provider)
    {
        var id = provider.S("id");
        var name = provider.S("name") is { Length: > 0 } shown ? shown : id;
        var canonical = provider.S("canonical");
        return canonical.Length > 0 && canonical != id ? $"{name} ({id})" : name;
    }

    private static string ProviderSubtitle(JsonElement provider) => J.Join(
    [
        ProviderCategoryLabel(provider.S("category")),
        provider.S("canonical").Length > 0 ? Loc.T("manage.instance_of", ("canonical", provider.S("canonical"))) : "",
        provider.B("connected") ? Loc.T("manage.connected") : Loc.T("manage.no_key_yet"),
        Loc.T("manage.model_s", ("models", provider.S("models"))),
        provider.S("baseURL"),
        provider.B("custom") ? Loc.T("manage.added_by_you") : "",
    ], " · ");

    /// <summary>A key (or a new item) connects and lists models; otherwise the edit only updates fields.
    /// Multi-key instances carry their catalog id so the core stores them under its canonical entry;
    /// Azure/Bedrock carry their extra fields on either frame.</summary>
    private static string ProviderSave(JsonObject provider, string? before)
    {
        var id = provider.Str("id").ToLowerInvariant();
        var catalogId = provider.Str("catalogId");
        var isAzure = IsAzureItem(provider);
        var isBedrock = IsBedrockItem(provider);
        var azure = provider.Str("azureResourceName");
        var profile = provider.Str("awsProfile");
        var region = provider.Str("awsRegion");
        if (provider.Str("apiKey").Length > 0 || before is null)
        {
            return F("provider-connect",
                ("id", N(id)),
                ("catalogId", catalogId.Length > 0 && catalogId.ToLowerInvariant() != id ? N(catalogId.ToLowerInvariant()) : null),
                ("name", provider.Str("name") is { Length: > 0 } name ? N(name) : null),
                ("baseURL", provider.Str("baseURL") is { Length: > 0 } url ? N(url) : null),
                ("apiKey", provider.Str("apiKey") is { Length: > 0 } key ? N(key) : null),
                ("azureResourceName", isAzure && azure.Length > 0 ? N(azure) : null),
                ("awsProfile", isBedrock ? N(profile) : null),
                ("awsRegion", isBedrock && region.Length > 0 ? N(region) : null),
                ("models", provider["modelIds"] is JsonArray ids && ids.Count > 0 ? ids.DeepClone() : null));
        }
        // catalogId rides along on updates too (including one equal to the id, which clears
        // a stored canonical): editing it must do something, not silently keep the old catalog.
        return F("provider-update",
            ("id", N(provider.Str("id"))),
            ("catalogId", catalogId.Length > 0 ? N(catalogId.ToLowerInvariant()) : null),
            ("name", N(provider.Str("name"))),
            ("baseURL", provider.Str("baseURL") is { Length: > 0 } url2 ? N(url2) : null),
            ("azureResourceName", isAzure ? N(azure) : null),
            ("awsProfile", isBedrock ? N(profile) : null),
            ("awsRegion", isBedrock ? N(region) : null),
            ("models", provider["modelIds"] is JsonArray ids2 ? ids2.DeepClone() : null));
    }

    private static readonly PerLanguage<EntityDef> wordsProviders = new(() => new(
        "providers", Loc.T("manage.model_providers"), Loc.T("manage.pick_from_the_list_or_add"),
        F("settings-get"), "settings",
        // Grouped as the web cards are: API key, then plan, then local, then the rest.
        reply => reply.A("settings.providers")
            .OrderBy(provider => ProviderCategoryRank(provider.S("category")))
            .ThenBy(provider => provider.S("id"), StringComparer.Ordinal),
        provider => provider.S("id"),
        ProviderTitle,
        ProviderSubtitle,
        New: () => J.O(("id", N("")), ("catalogId", N("")), ("name", N("")), ("baseURL", N("")), ("apiKey", N("")), ("azureResourceName", N("")), ("awsProfile", N("")), ("awsRegion", N("")), ("modelIds", new JsonArray())),
        Save: ProviderSave,
        Delete: provider => F("provider-remove", ("id", N(provider.S("id")))),
        Fields:
        [
            new("id", Loc.T("manage.provider_id"), Hint: Loc.T("manage.an_id_from_the_list_such"), OptionsFrom: "catalog"),
            new("catalogId", Loc.T("manage.provider_catalog_id"), Hint: Loc.T("manage.catalog_id_hint"), OptionsFrom: "catalog"),
            new("name", Loc.T("common.display_name")),
            new("baseURL", "API base URL", Hint: Loc.T("manage.required_when_you_add_your_own")),
            new("apiKey", "API key", FieldKind.Secret, Loc.T("manage.empty_keep_the_current_key")),
            new("azureResourceName", Loc.T("manage.azure_resource_name"), ShowWhen: IsAzureItem),
            new("awsProfile", Loc.T("manage.aws_profile"), Hint: Loc.T("manage.aws_bedrock_hint"), ShowWhen: IsBedrockItem),
            new("awsRegion", Loc.T("manage.aws_region"), Hint: Loc.T("manage.aws_bedrock_hint"), ShowWhen: IsBedrockItem),
            new("modelIds", Loc.T("manage.model_names_one_per_line"), FieldKind.List, Loc.T("manage.for_endpoints_that_cannot_list_their")),
        ],
        Requests: ["provider-connect", "provider-update", "provider-remove", "chatgpt-plan-connect", "copilot-plan-connect"],
        Actions:
        [
            new(Loc.T("manage.connect_a_chatgpt_monthly_plan"), (_, _) => F("chatgpt-plan-connect"), Reply: "provider-auth-url", ForItem: false, Confirm: Loc.T("manage.monthly_plan_risk")),
            new(Loc.T("manage.connect_github_copilot_plan"), (_, _) => F("copilot-plan-connect"), Reply: "provider-auth-url", ForItem: false, Confirm: Loc.T("manage.monthly_plan_risk")),
            new(Loc.T("manage.connect_opencode_go"), (_, input) => F("provider-connect", ("id", N("opencode-go")), ("apiKey", input.Str("apiKey") is { Length: > 0 } key ? N(key) : null)),
                Ask: [new("apiKey", "API key", FieldKind.Secret, Loc.T("manage.opencode_go_hint"))], ForItem: false),
            new(Loc.T("manage.install_and_connect_antigravity"), (_, _) => F("runtime-install", ("id", N("antigravity-cli")), ("connect", JsonValue.Create(true))),
                ForItem: false, Confirm: Loc.T("manage.antigravity_hint")),
            new(Loc.T("manage.install_and_connect_a_claude_monthly"), (_, _) => InstallClaude(), ForItem: false, Confirm: ClaudeDisclosure),
            new(Loc.T("manage.fetch_the_model_list_again"), (provider, _) => F("provider-connect", ("id", N(provider.S("id"))))),
        ],
        Logo: provider => ProviderLogos.ForId(provider.S("logoId").Length > 0 ? provider.S("logoId") : provider.S("canonical").Length > 0 ? provider.S("canonical") : provider.S("id"))));
    public static EntityDef Providers => wordsProviders.Value;

    // ---------- agent CLIs (ACP) and model servers on the core's machine ----------

    /// <summary>The component of the Claude plan in the runtimes list; Mimi does not ship it.</summary>
    public const string ClaudeComponentId = "claude-plan";

    /// <summary>What the person agrees to before it is downloaded.</summary>
    public static string ClaudeDisclosure =>
        Loc.T("manage.monthly_plan_risk") + "\n\n" + Loc.T("manage.anthropics_component_not_open_source");

    /// <summary>One click: install if it is missing, then connect.</summary>
    public static string InstallClaude() => F("runtime-install", ("id", N(ClaudeComponentId)), ("connect", JsonValue.Create(true)));

    private static bool IsClaudeComponent(JsonElement runtime) => runtime.S("id") == ClaudeComponentId;

    private static string RuntimeState(JsonElement runtime) => J.Join(
    [
        runtime.B("busy") ? Loc.T("manage.installing_removing") : runtime.B("connected") ? Loc.T("manage.connected") : runtime.B("installed") ? Loc.T("manage.found_not_connected_yet") : Loc.T("manage.not_installed"),
        runtime.S("source") switch
        {
            "managed" => Loc.T("manage.installed_by_mimi", ("managedVersion", runtime.S("managedVersion"))),
            "override" => Loc.T("common.using", ("name", runtime.S("pathEnv"))),
            "system" => Loc.T("manage.installed_on_the_computer"),
            _ => runtime.B("canInstall") ? Loc.T("manage.can_be_installed_through_mimi", ("pinnedVersion", runtime.S("pinnedVersion"))) : Loc.T("manage.install_it_yourself"),
        },
        runtime.B("updateAvailable") ? Loc.T("manage.new_version_available", ("pinnedVersion", runtime.S("pinnedVersion"))) : "",
        runtime.S("problem"),
    ], " · ");

    private static readonly PerLanguage<EntityDef> wordsRuntimes = new(() => new(
        "runtimes", Loc.T("manage.claude_monthly_plan_and_clis_used"),
        Loc.T("manage.the_claude_component_gemini_cli_codex"),
        F("runtimes-list"), "runtimes",
        reply => reply.A("runtimes"),
        runtime => runtime.S("id"),
        runtime => runtime.S("name"),
        RuntimeState,
        Fields:
        [
            new("path", Loc.T("manage.file_in_use"), FieldKind.ReadOnly),
            new("loginHint", Loc.T("manage.how_to_sign_in"), FieldKind.ReadOnly),
            new("installHint", Loc.T("manage.install_it_yourself"), FieldKind.ReadOnly),
            new("pathEnv", Loc.T("manage.variable_that_points_to_your_own"), FieldKind.ReadOnly),
        ],
        Requests: ["runtimes-list", "runtime-connect", "runtime-install", "runtime-uninstall"],
        Actions:
        [
            // Also for someone connected before an update took the component out of the app.
            new(Loc.T("common.install_and_connect_claude"), (_, _) => InstallClaude(),
                Confirm: ClaudeDisclosure,
                When: runtime => IsClaudeComponent(runtime) && !(runtime.B("installed") && runtime.B("connected")) && !runtime.B("busy")),
            new(Loc.T("manage.connect"), (runtime, _) => F("runtime-connect", ("id", N(runtime.S("id")))),
                When: runtime => !IsClaudeComponent(runtime) && runtime.B("installed") && !runtime.B("connected") && !runtime.B("busy")),
            new(Loc.T("manage.fetch_the_model_list_again"), (runtime, _) => F("runtime-connect", ("id", N(runtime.S("id")))),
                When: runtime => !IsClaudeComponent(runtime) && runtime.B("installed") && runtime.B("connected") && !runtime.B("busy")),
            new(Loc.T("manage.install_through_mimi"), (runtime, _) => F("runtime-install", ("id", N(runtime.S("id")))),
                Confirm: Loc.T("manage.mimi_will_download_this_cli_developers"),
                When: runtime => !IsClaudeComponent(runtime) && runtime.B("canInstall") && !runtime.B("installed") && !runtime.B("busy")),
            new(Loc.T("manage.update_to_the_new_version"), (runtime, _) => F("runtime-install", ("id", N(runtime.S("id")))),
                Confirm: Loc.T("manage.download_the_new_version_from_npm"),
                When: runtime => runtime.B("updateAvailable") && !runtime.B("busy")),
            new(Loc.T("manage.remove_the_one_mimi_installed"), (runtime, _) => F("runtime-uninstall", ("id", N(runtime.S("id")))),
                Confirm: Loc.T("manage.delete_the_cli_mimi_installed_one"),
                When: runtime => runtime.S("managedVersion").Length > 0 && !runtime.B("busy")),
            new(Loc.T("manage.disconnect"), (runtime, _) => F("provider-remove", ("id", N(runtime.S("providerId")))),
                Confirm: Loc.T("manage.remove_this_clis_models_from_the"),
                When: runtime => runtime.B("connected")),
        ],
        ReloadOn: ["settings"],
        // The Antigravity row (Google AI Ultra) arrives with the server's runtimes list like every
        // other CLI; its tile aliases through its provider id to the google-ultra logo.
        Logo: runtime => ProviderLogos.ForId(runtime.S("providerId").Length > 0 ? runtime.S("providerId") : runtime.S("id"))));
    public static EntityDef Runtimes => wordsRuntimes.Value;

    private static readonly PerLanguage<EntityDef> wordsLocalServers = new(() => new(
        "local-servers", Loc.T("manage.local_models_ollama_lm_studio"),
        Loc.T("manage.detected_automatically_on_the_computer"),
        F("runtimes-list"), "runtimes",
        reply => reply.A("local"),
        server => server.S("id"),
        server => server.S("name"),
        server => server.B("running")
            ? J.Join([Loc.T("manage.active"), Loc.T("manage.model_s", ("models", server.A("models").Count())), server.B("connected") ? Loc.T("manage.connected") : "", server.B("changed") ? Loc.T("manage.model_list_changed") : ""], " · ")
            : J.Join([server.B("connected") ? Loc.T("manage.connected_but_not_responding_now") : Loc.T("manage.not_found"), server.S("baseURL")], " · "),
        Fields: [new("baseURL", Loc.T("manage.address_checked"), FieldKind.ReadOnly)],
        Requests: ["local-connect"],
        Actions:
        [
            new(Loc.T("manage.connect"), (server, _) => F("local-connect", ("id", N(server.S("id")))), When: server => server.B("running") && !server.B("connected")),
            new(Loc.T("manage.fetch_the_model_list_again"), (server, _) => F("local-connect", ("id", N(server.S("id")))), When: server => server.B("running") && server.B("connected")),
            new(Loc.T("manage.disconnect"), (server, _) => F("provider-remove", ("id", N(server.S("id")))),
                Confirm: Loc.T("manage.remove_this_servers_local_models_from"), When: server => server.B("connected")),
        ],
        ReloadOn: ["settings"],
        // Ollama, LM Studio and vLLM rows alike; the tile is their own logo file.
        Logo: server => ProviderLogos.ForId(server.S("id"))));
    public static EntityDef LocalServers => wordsLocalServers.Value;

    /// <summary>One usage row's detail line: HTTP/outcome, agent, TTFT and the token split (old rows show "—").</summary>
    private static string UsageSubtitle(JsonElement row)
    {
        static long Num(JsonElement row, string path) => row.At(path).ValueKind == JsonValueKind.Number && row.At(path).TryGetInt64(out var n) ? n : 0;
        var total = Num(row, "inputTokens") + Num(row, "outputTokens");
        var http = row.S("httpStatus") is { Length: > 0 } status ? status : row.S("outcome") is { Length: > 0 } outcome ? outcome : "—";
        var ttft = row.S("ttftMs") is { Length: > 0 } ms ? $"{ms} ms" : "—";
        return J.Join([
            http, row.S("agent"), $"TTFT {ttft}",
            Loc.T("manage.usage_tokens", ("input", Num(row, "inputTokens").ToString(System.Globalization.CultureInfo.InvariantCulture)), ("output", Num(row, "outputTokens").ToString(System.Globalization.CultureInfo.InvariantCulture))),
            Loc.T("usage.tokens_total", ("total", total.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            row.B("costUnknown") ? Loc.T("manage.price_unknown") : "",
        ], " · ");
    }

    /// <summary>The frame asking for the usage history in one window. The window is the screen's
    /// choice, not the definition's, so re-asking after leaving and returning keeps that window
    /// instead of silently falling back to the default day. A missing window means the default day.</summary>
    public static string ModelUsageLoad(int sinceHours) =>
        F("model-usage", ("limit", JsonValue.Create(200)), ("sinceHours", JsonValue.Create(sinceHours > 0 ? sinceHours : 24)));

    private static readonly PerLanguage<EntityDef> wordsModelUsage = new(() => new(
        "model-usage", Loc.T("manage.model_usage_audit"), Loc.T("manage.which_model_actually_answered"),
        // The history screen filters by window on the server (default: the last day, bounded rows);
        // ManagePage re-asks with ModelUsageLoad(ui.Hours) once the person has picked a window.
        ModelUsageLoad(24), "model-usage",
        reply => reply.A("rows"),
        row => row.At("id").GetRawText(),
        row => $"{row.S("provider")}/{row.S("model")}",
        UsageSubtitle,

        Fields:
        [
            new("createdAt", Loc.T("manage.when"), FieldKind.ReadOnly),
            new("agent", Loc.T("manage.which_agent"), FieldKind.ReadOnly),
            new("provider", Loc.T("manage.provider_id"), FieldKind.ReadOnly),
            new("model", Loc.T("manage.model"), FieldKind.ReadOnly),
            new("outcome", Loc.T("usage.outcome"), FieldKind.ReadOnly),
            new("httpStatus", Loc.T("usage.http_status"), FieldKind.ReadOnly),
            new("durationMs", Loc.T("usage.duration_ms"), FieldKind.ReadOnly),
            new("ttftMs", Loc.T("usage.ttft_ms"), FieldKind.ReadOnly),
            new("inputTokens", Loc.T("manage.input_tokens"), FieldKind.ReadOnly),
            new("outputTokens", Loc.T("manage.output_tokens"), FieldKind.ReadOnly),
            new("reasoningTokens", Loc.T("usage.reasoning_tokens"), FieldKind.ReadOnly),
            new("cacheReadTokens", Loc.T("usage.cache_read"), FieldKind.ReadOnly),
            new("cacheWriteTokens", Loc.T("usage.cache_write"), FieldKind.ReadOnly),
            new("costUsd", Loc.T("manage.cost_usd"), FieldKind.ReadOnly),
            new("requestId", Loc.T("usage.request_id"), FieldKind.ReadOnly),
            new("stopReason", Loc.T("usage.stop_reason"), FieldKind.ReadOnly),
            new("endpoint", Loc.T("usage.endpoint"), FieldKind.ReadOnly),
            new("method", Loc.T("usage.method"), FieldKind.ReadOnly),
            new("streaming", Loc.T("usage.streaming"), FieldKind.ReadOnly),
            new("protocol", Loc.T("usage.protocol"), FieldKind.ReadOnly),
            new("product", Loc.T("usage.product"), FieldKind.ReadOnly),
            new("sessionId", Loc.T("usage.session"), FieldKind.ReadOnly),
            new("userAgent", Loc.T("usage.user_agent"), FieldKind.ReadOnly),
            new("location", Loc.T("usage.location"), FieldKind.ReadOnly),
            new("headers.accept", "accept", FieldKind.ReadOnly),
            new("headers.content-type", "content-type", FieldKind.ReadOnly),
            new("headers.user-agent", "user-agent", FieldKind.ReadOnly),
            new("headers.x-opencode-session", "x-opencode-session", FieldKind.ReadOnly),
        ],
        Requests: ["model-usage"],
        Logo: row => ProviderLogos.FamilyForModel($"{row.S("provider")}/{row.S("model")}")));
    public static EntityDef ModelUsage => wordsModelUsage.Value;

    /// <summary>
    /// Per-model prices the user types in themselves (USD per 1M tokens). They outrank the
    /// provider's own API prices and the public catalog, and are stored in the shared `ui`
    /// settings (`mimi.modelPrice.&lt;provider&gt;/&lt;model&gt;`) so they sync across devices and
    /// never live in shipped files. Empty input+output clears the user's price.
    /// </summary>
    private static readonly PerLanguage<EntityDef> wordsModelPrices = new(() => new(
        "model-prices", Loc.T("manage.model_prices"), Loc.T("manage.model_prices_lead"),
        F("settings-get"), "settings",
        reply => reply.A("settings.models"),
        row => row.S("ref"),
        row => row.S("ref"),
        row => J.Join([row.B("costUnknown") ? Loc.T("manage.price_unknown") : row.S("costSource") == "user" ? Loc.T("manage.price_from_you") : row.S("costSource") == "provider" ? Loc.T("manage.price_from_provider") : Loc.T("manage.price_from_catalog")]),
        Save: (item, _) => ModelPriceFrame(item),
        Fields:
        [
            new("ref", Loc.T("manage.model"), FieldKind.ReadOnly),
            new("userPrice.input", "input (USD/1M)", FieldKind.Number, Loc.T("manage.model_prices_lead")),
            new("userPrice.output", "output (USD/1M)", FieldKind.Number),
            new("userPrice.cacheRead", "cache read (USD/1M)", FieldKind.Number, Loc.T("manage.empty_means_the_input_rate")),
            new("userPrice.cacheWrite", "cache write (USD/1M)", FieldKind.Number, Loc.T("manage.empty_means_the_input_rate")),
        ],
        Requests: ["ui-set"],
        ReloadOn: ["settings", "ui"]));
    public static EntityDef ModelPrices => wordsModelPrices.Value;

    /// <summary>The `ui-set` frame storing (or clearing) one model's user-entered price.</summary>
    private static string ModelPriceFrame(JsonObject item)
    {
        var row = JsonDocument.Parse(item.ToJsonString()).RootElement;
        string? Num(string key) => row.At($"userPrice.{key}") is { ValueKind: JsonValueKind.Number } number ? number.GetRawText() : null;
        var input = Num("input");
        var output = Num("output");
        var cacheRead = Num("cacheRead");
        var cacheWrite = Num("cacheWrite");
        var values = new JsonObject();
        var key = $"mimi.modelPrice.{item.Str("ref")}";
        if (input is not null && output is not null)
        {
            var json = $"{{\"input\":{input},\"output\":{output}{(cacheRead is null ? "" : $",\"cacheRead\":{cacheRead}")}{(cacheWrite is null ? "" : $",\"cacheWrite\":{cacheWrite}")}}}";
            values[key] = JsonValue.Create(json);
        }
        else
        {
            values[key] = null;
        }
        return F("ui-set", ("values", values));
    }

    /// <summary>The "แอปและระบบ" form: what settings-save accepts, read from the settings view.</summary>
    private static readonly PerLanguage<EntityDef> wordsGeneral = new(() => new(
        "general", Loc.T("manage.default_models_space_and_sessions"), Loc.T("manage.used_by_agents_that_choose_nothing"),
        F("settings-get"), "settings",
        reply => reply.At("settings") is { ValueKind: JsonValueKind.Object } settings
            ? [JsonDocument.Parse(J.O(
                ("defaults", Node(settings.At("defaults")) ?? new JsonObject()),
                ("timezone", N(settings.S("timezone"))),
                ("session", J.O(("idleMinutes", settings.At("sessionIdleMinutes").ValueKind == JsonValueKind.Number ? settings.At("sessionIdleMinutes").GetInt32() : 0), ("maxTokens", settings.At("sessionMaxTokens").ValueKind == JsonValueKind.Number ? settings.At("sessionMaxTokens").GetInt64() : 0),
                    // The dropdown holds words, so the size travels as one; the core reads it back as a number.
                    ("compactAtTokens", settings.At("sessionCompactAtTokens").ValueKind == JsonValueKind.Number ? settings.At("sessionCompactAtTokens").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) : "0"))),
                ("storage", J.O(("mediaQuotaMb", settings.At("storage.media.quotaBytes").ValueKind == JsonValueKind.Number ? settings.At("storage.media.quotaBytes").GetInt64() / 1048576 : 0),
                    ("userMediaQuotaMb", settings.At("storage.userMedia.quotaBytes").ValueKind == JsonValueKind.Number ? settings.At("storage.userMedia.quotaBytes").GetInt64() / 1048576 : 0),
                    ("chatQuotaMb", settings.At("storage.chat.quotaBytes").ValueKind == JsonValueKind.Number ? settings.At("storage.chat.quotaBytes").GetInt64() / 1048576 : 0))),
                ("allowedDirs", Arr(settings.Strings("allowedDirs"))),
                ("projectRoots", Arr(settings.Strings("projectRoots"))),
                ("fallback", J.O(("models", Arr(settings.Strings("fallbackModels"))),
                    ("cooldownSeconds", settings.At("fallbackCooldownSeconds").ValueKind == JsonValueKind.Number ? settings.At("fallbackCooldownSeconds").GetInt32() : 60))),
                ("used", N(Loc.T("manage.chat_media_your_pictures_models_messages", ("chatMedia", Mb(settings.At("storage.media.usedBytes"))), ("userMedia", Mb(settings.At("storage.userMedia.usedBytes"))), ("messages", Mb(settings.At("storage.chat.usedBytes"))), ("spentTodayUsd", settings.S("spentTodayUsd"))) + (settings.B("spentTodayIncomplete") ? Loc.T("manage.spent_incomplete") : "")))
              ).ToJsonString()).RootElement.Clone()]
            : [],
        _ => "general",
        _ => Loc.T("manage.default_models_and_system"),
        item => item.S("used"),
        Save: (form, _) => F("settings-save", ("defaults", form["defaults"]?.DeepClone()), ("timezone", form["timezone"]?.DeepClone()), ("session", form["session"]?.DeepClone()),
            ("storage", form["storage"]?.DeepClone()), ("allowedDirs", form["allowedDirs"]?.DeepClone()), ("projectRoots", form["projectRoots"]?.DeepClone()),
            ("fallback", form["fallback"]?.DeepClone())),
        Fields:
        [
            new("used", Loc.T("manage.used_so_far"), FieldKind.ReadOnly),
            new("defaults.model", Loc.T("manage.default_main_model"), FieldKind.Choice, OptionsFrom: "models"),
            new("defaults.small_model", Loc.T("manage.default_small_model"), FieldKind.Choice, OptionsFrom: "models"),
            new("defaults.vision_model", Loc.T("manage.default_image_reader"), FieldKind.Choice, OptionsFrom: "models"),
            new("defaults.transcript_model", Loc.T("manage.default_transcriber"), FieldKind.Choice, OptionsFrom: "models"),
            new("defaults.web_model", Loc.T("manage.default_web_model"), FieldKind.Choice, Loc.T("manage.default_web_model_hint"), OptionsFrom: "models"),
            new("defaults.image_model", Loc.T("manage.image_generation"), FieldKind.Choice, OptionsFrom: "models"),
            new("defaults.speech_model", Loc.T("manage.speech_generation"), FieldKind.Choice, OptionsFrom: "models"),
            new("defaults.speech_voice", Loc.T("manage.speech_voice"), FieldKind.Choice, Loc.T("manage.speech_voice_hint"), OptionsFrom: "speech-voices"),
            new("defaults.video_model", Loc.T("manage.video_generation"), FieldKind.Choice, OptionsFrom: "models"),
            new("timezone", Loc.T("manage.time_zone_iana_e_g_asia")),
            new("session.idleMinutes", Loc.T("manage.minutes_of_silence_before_a_new"), FieldKind.Number),
            new("session.maxTokens", Loc.T("manage.start_a_new_session_after_this"), FieldKind.Number),
            new("session.compactAtTokens", Loc.T("manage.compact_at"), FieldKind.Choice, Loc.T("manage.compact_at_help"),
                Options: [("0", Loc.T("manage.compact_auto")), ("128000", "128k"), ("200000", "200k"), ("300000", "300k"), ("400000", "400k"), ("500000", "500k"), ("1000000", "1M")], NoEmpty: true),
            new("storage.mediaQuotaMb", Loc.T("manage.chat_media_quota_mb_0_default"), FieldKind.Number),
            new("storage.userMediaQuotaMb", Loc.T("manage.quota_for_your_pictures_models_mb"), FieldKind.Number),
            new("storage.chatQuotaMb", Loc.T("manage.message_quota_mb"), FieldKind.Number),
            new("allowedDirs", Loc.T("manage.folders_agents_can_reach_on_the"), FieldKind.List),
            new("projectRoots", Loc.T("manage.project_folders_where_commands_may_run"), FieldKind.List),
            new("fallback.models", Loc.T("manage.fallback_models_in_order"), FieldKind.List, Loc.T("manage.fallback_models_hint"), OptionsFrom: "models"),
            new("fallback.cooldownSeconds", Loc.T("manage.fallback_cooldown_seconds"), FieldKind.Number, Loc.T("manage.fallback_cooldown_hint")),
        ],
        Requests: ["settings-save"],
        Single: true));
    public static EntityDef General => wordsGeneral.Value;

    private static string Mb(JsonElement bytes) => bytes.ValueKind == JsonValueKind.Number ? $"{bytes.GetInt64() / 1048576.0:0.#} MB" : "?";

    private static readonly PerLanguage<EntityDef> wordsPreferences = new(() => new(
        "preferences", Loc.T("manage.budget_notifications"), Loc.T("manage.stop_calling_models_once_todays_budget"),
        F("settings-get"), "settings",
        reply => reply.At("settings.preferences") is { ValueKind: JsonValueKind.Object } preferences ? [preferences] : [],
        _ => "preferences",
        _ => Loc.T("manage.budget_notifications"),
        preferences => J.Join([preferences.S("dailyBudgetUsd") is { Length: > 0 } budget ? Loc.T("manage.budget_day", ("budget", budget)) : Loc.T("manage.no_budget_limit"), preferences.S("quietFrom") is { Length: > 0 } from ? Loc.T("manage.quiet", ("from", from), ("quietTo", preferences.S("quietTo"))) : ""], " · "),
        Save: (preferences, _) => F("preferences-save", ("preferences", preferences)),
        Fields:
        [
            new("dailyBudgetUsd", Loc.T("manage.daily_budget_usd_empty_no_limit"), FieldKind.Number),
            new("quietFrom", Loc.T("manage.quiet_hours_start_e_g_22")),
            new("quietTo", Loc.T("manage.quiet_hours_end_e_g_07")),
            new("pushKinds", Loc.T("manage.kinds_pushed_to_devices_reminder_task"), FieldKind.List),
            new("urgentApprovals", Loc.T("manage.approval_requests_still_pop_up_in"), FieldKind.Bool),
            new("mutedAgents", Loc.T("manage.mute_these_agents"), FieldKind.List, OptionsFrom: "agents"),
        ],
        Requests: ["preferences-save"],
        Single: true));
    public static EntityDef Preferences => wordsPreferences.Value;

    private static readonly PerLanguage<EntityDef> wordsProfile = new(() => new(
        "profile", Loc.T("manage.my_profile"), Loc.T("manage.facts_about_you_that_agents_know"),
        F("profile-get"), "profile",
        reply => reply.At("profile") is { ValueKind: JsonValueKind.Object } profile ? [profile] : [],
        _ => "profile",
        _ => Loc.T("manage.my_profile"),
        profile => Loc.T("manage.item_s", ("count", profile.A("fields").Count())),
        Save: (profile, _) => F("profile-save", ("profile", profile)),
        Fields:
        [
            new("fields", Loc.T("manage.my_information"), FieldKind.Rows, Loc.T("manage.agents_know_these_according_to_who"), NewRow: ServerFields.NewProfileField, Children:
            [
                new("label", Loc.T("manage.what_it_is_called_e_g")),
                new("value", Loc.T("common.value"), FieldKind.Multiline),
                new("visibleTo", Loc.T("manage.who_can_see_it"), FieldKind.Audience),
                new("localOnly", Loc.T("manage.keep_on_this_computer_only_not"), FieldKind.Bool),
                new("key", Loc.T("manage.key_a_z_0_9_starts"), Hint: Loc.T("manage.the_name_agents_refer_to_e")),
            ]),
        ],
        Requests: ["profile-save"],
        Single: true));
    public static EntityDef Profile => wordsProfile.Value;

    private static readonly PerLanguage<EntityDef> wordsMemory = new(() => new(
        "memory", Loc.T("manage.memory"), Loc.T("manage.what_mimi_remembers_about_you_shared"),
        F("memory-list"), "memory",
        reply => reply.A("entries"),
        entry => entry.S("path"),
        entry => entry.S("path"),
        entry => J.Join([Loc.T("manage.layer", ("layer", entry.S("layer"))), entry.S("description"), When(entry.S("updatedAt"))], " · "),
        New: () => J.O(("path", N("")), ("description", N("")), ("content", N(""))),
        Save: (entry, _) => F("memory-save", ("path", N(entry.Str("path"))), ("description", N(entry.Str("description"))), ("content", N(entry.Str("content")))),
        Delete: entry => F("memory-delete", ("path", N(entry.S("path")))),
        Fields: [new("path", Loc.T("manage.memory_file_name_e_g_people")), new("description", Loc.T("manage.short_description")), new("content", Loc.T("manage.content"), FieldKind.Multiline), new("layer", Loc.T("manage.layer_2"), FieldKind.ReadOnly), new("updatedAt", Loc.T("manage.last_edited"), FieldKind.ReadOnly)],
        Requests: ["memory-save", "memory-delete"],
        ReloadOn: []));
    public static EntityDef Memory => wordsMemory.Value;

    private static readonly PerLanguage<EntityDef> wordsGrants = new(() => new(
        "grants", Loc.T("manage.always_allow_permissions"), Loc.T("manage.tools_you_pressed_always_allow_for"),
        F("settings-get"), "settings",
        reply => reply.At("settings.permissionAgentGrants") is { ValueKind: JsonValueKind.Object } grants
            ? grants.EnumerateObject().SelectMany(agent => agent.Value.ValueKind == JsonValueKind.Array
                ? agent.Value.EnumerateArray().Select(tool => JsonDocument.Parse(J.O(("agent", N(agent.Name)), ("tool", N(tool.GetString() ?? ""))).ToJsonString()).RootElement.Clone())
                : [])
            : [],
        grant => $"{grant.S("agent")}:{grant.S("tool")}",
        grant => grant.S("tool"),
        grant => grant.S("agent") == "*" ? Loc.T("manage.every_agent") : grant.S("agent"),
        Delete: grant => F("permission-revoke", ("tool", N(grant.S("tool"))), ("agent", grant.S("agent") == "*" ? null : N(grant.S("agent")))),
        Fields: [new("agent", "agent", FieldKind.ReadOnly), new("tool", Loc.T("common.tool"), FieldKind.ReadOnly)],
        Requests: ["permission-revoke"],
        ReloadOn: []));
    public static EntityDef Grants => wordsGrants.Value;

    private static readonly PerLanguage<EntityDef> wordsBackups = new(() => new(
        "backups", Loc.T("manage.backup_restore_data"), Loc.T("manage.back_up_your_data_folder_and"),
        F("backups-list"), "backups",
        reply => reply.A("backups"),
        backup => backup.S("name"),
        backup => backup.S("name"),
        backup => $"{Mb(backup.At("bytes"))} · {When(backup.S("createdAt"))}",
        Fields: [new("name", Loc.T("common.file"), FieldKind.ReadOnly), new("bytes", Loc.T("manage.size_bytes"), FieldKind.ReadOnly), new("createdAt", Loc.T("common.created"), FieldKind.ReadOnly)],
        Requests: ["backup-create"],
        Actions:
        [
            new(Loc.T("manage.download"), (_, _) => null, DownloadPath: backup => ($"/api/backups/{Uri.EscapeDataString(backup.S("name"))}", backup.S("name"))),
            new(Loc.T("manage.back_up_now"), (_, input) => F("backup-create", ("includeSecrets", input["includeSecrets"]?.DeepClone() ?? false)),
                Ask: [new("includeSecrets", Loc.T("manage.include_secrets_keep_the_file_safe"), FieldKind.Bool)], ForItem: false),
            new(Loc.T("manage.download_all_chats_csv"), (_, _) => null, DownloadPath: _ => ("/api/export/chats.csv", "mimi-chats.csv"), ForItem: false),
        ]));
    public static EntityDef Backups => wordsBackups.Value;

    private static readonly PerLanguage<EntityDef> wordsPushDevices = new(() => new(
        "push", Loc.T("manage.devices_that_receive_notifications"), Loc.T("manage.browsers_and_mobile_apps_that_receive"),
        F("push-devices"), "push-devices",
        reply => reply.A("devices"),
        device => device.S("endpoint"),
        device => device.S("label") is { Length: > 0 } label ? label : Loc.T("manage.device"),
        device => J.Join([device.S("service"), device.S("lastOkAt") is { Length: > 0 } ok ? Loc.T("manage.last_delivered", ("time", When(ok))) : ""], " · "),
        Delete: device => F("push-unsubscribe", ("endpoint", N(device.S("endpoint")))),
        Fields: [new("label", Loc.T("common.name"), FieldKind.ReadOnly), new("service", Loc.T("manage.service"), FieldKind.ReadOnly), new("endpoint", "endpoint", FieldKind.ReadOnly)],
        Requests: ["push-unsubscribe", "push-test"],
        Actions: [new(Loc.T("manage.send_a_test"), (_, _) => F("push-test"), ForItem: false)]));
    public static EntityDef PushDevices => wordsPushDevices.Value;

    private static readonly PerLanguage<EntityDef> wordsTunnel = new(() => new(
        "tunnel", Loc.T("manage.access_from_the_internet_cloudflare"), Loc.T("manage.opens_the_core_on_this_computer"),
        F("settings-get"), "settings",
        reply => reply.At("settings.tunnel") is { ValueKind: JsonValueKind.Object } tunnel ? [tunnel] : [],
        _ => "tunnel",
        tunnel => tunnel.S("state") switch { "on" => Loc.T("manage.on"), "starting" => Loc.T("manage.turning_on"), "error" => Loc.T("manage.could_not_turn_on"), "missing" => Loc.T("manage.cloudflared_is_not_installed"), _ => Loc.T("manage.off") },
        tunnel => J.Join([tunnel.S("url"), tunnel.S("error"), tunnel.S("hint"), tunnel.S("unavailable")], " · "),
        Fields: [new("state", Loc.T("common.status"), FieldKind.ReadOnly), new("url", Loc.T("manage.address"), FieldKind.ReadOnly), new("mode", Loc.T("manage.mode"), FieldKind.ReadOnly), new("error", Loc.T("manage.error_2"), FieldKind.ReadOnly), new("hint", Loc.T("manage.how_to_install"), FieldKind.ReadOnly)],
        Requests: ["tunnel-start", "tunnel-stop"],
        Actions:
        [
            new(Loc.T("manage.turn_the_tunnel_on"), (_, _) => F("tunnel-start"), ForItem: false),
            new(Loc.T("manage.turn_the_tunnel_off"), (_, _) => F("tunnel-stop"), ForItem: false),
        ],
        Single: true));
    public static EntityDef Tunnel => wordsTunnel.Value;

    /// <summary>The accounts gateway's own account: 2FA and the password (HTTP routes; a single core has none).</summary>
    private static readonly PerLanguage<EntityDef> wordsGatewayAccount = new(() => new(
        "account", Loc.T("manage.account_signed_in_through_the_accounts"), Loc.T("manage.two_step_verification_2fa_and_password"),
        null, "",
        _ => [JsonDocument.Parse("""{"name":"account"}""").RootElement.Clone()],
        _ => "account",
        _ => Loc.T("manage.2fa_and_password"),
        _ => Loc.T("manage.use_the_buttons_above"),
        Fields: [],
        Actions:
        [
            new(Loc.T("manage.view_2fa_status"), (_, _) => null, GetPath: "/auth/session", ForItem: false),
            new(Loc.T("manage.start_setting_up_2fa"), (_, _) => null, Ask: [new("password", Loc.T("manage.password_to_confirm_it_is_you"), FieldKind.Secret)], PostPath: "/auth/2fa/setup", ForItem: false),
            new(Loc.T("manage.confirm_and_turn_on_2fa"), (_, _) => null, Ask: [new("code", Loc.T("manage.6_digit_code_from_your_authenticator"), Hint: Loc.T("manage.after_confirming_10_backup_codes_are"))], PostPath: "/auth/2fa/enable", ForItem: false),
            new(Loc.T("manage.create_new_backup_codes"), (_, _) => null, Ask: [new("password", Loc.T("common.password"), FieldKind.Secret)], PostPath: "/auth/2fa/recovery", ForItem: false),
            new(Loc.T("manage.turn_off_2fa"), (_, _) => null, Ask: [new("password", Loc.T("common.password"), FieldKind.Secret), new("code", Loc.T("manage.current_6_digit_code"))], PostPath: "/auth/2fa/disable", ForItem: false, Confirm: Loc.T("manage.turn_off_two_step_verification")),
            new(Loc.T("manage.change_password"), (_, _) => null, Ask: [new("current", Loc.T("manage.current_password"), FieldKind.Secret), new("next", Loc.T("manage.new_password_at_least_10_characters"), FieldKind.Secret)], PostPath: "/auth/password", ForItem: false),
        ]));
    public static EntityDef GatewayAccount => wordsGatewayAccount.Value;

    // ---------- the pages ----------

    private static readonly PerLanguage<IReadOnlyList<PageTab>> wordsHubTabs = new(() =>
    [
        new("models", Loc.T("manage.model_stack"), Presets.Lead, [Presets, ModelUsage, ModelPrices]),
        new("skills", "Skill", Skills.Lead, [Skills, McpSkills]),
        new("hooks", Loc.T("manage.hooks"), Hooks.Lead, [Hooks]),
        new("channels", Loc.T("manage.chat_channels"), Channels.Lead, [Channels]),
        new("team", Loc.T("manage.team_work_board"), Team.Lead, [Team]),
        new("nodes", Loc.T("manage.nodes_tools"), Loc.T("manage.everything_you_can_place_in_a"), [ToolPresets, CustomTools, McpServers, ImportedConnectors, Tools]),
        new("triggers", "Trigger", Triggers.Lead, [Triggers, TriggerPool]),
        new("accounts", Loc.T("common.accounts"), Loc.T("manage.accounts_mimi_uses_on_your_behalf"), [OAuthAccounts, MailAccounts, Connections, Calendar, ToolKeys]),
        new("secrets", Loc.T("manage.secrets"), Secrets.Lead, [Secrets]),
        new("knowledge", Loc.T("manage.knowledge"), Knowledge.Lead, [Knowledge]),
        new("wardrobe", Loc.T("manage.wardrobe"), Wardrobe.Lead, [Wardrobe]),
        new("backgrounds", Loc.T("manage.backgrounds"), Backgrounds.Lead, [Backgrounds]),
        new("packs", Loc.T("manage.packs"), Packs.Lead, [Packs]),
    ]);
    public static IReadOnlyList<PageTab> HubTabs => wordsHubTabs.Value;

    /// <summary>
    /// The settings as the web's menu of cards (app.js SETTINGS_PAGES), one page each — same names, same words.
    /// The native parts (the account card, the look of the app, this computer) are added to the pages by the app.
    /// </summary>
    private static readonly PerLanguage<IReadOnlyList<PageTab>> wordsSettingsTabs = new(() =>
    [
        new("account", Loc.T("manage.account_and_server"), Loc.T("manage.sign_out_password_the_server_in"), [GatewayAccount]),
        new("profile", Loc.T("manage.my_profile"), Loc.T("manage.facts_about_you_shared_by_every"), [Profile]),
        new("prefs", Loc.T("manage.budget_and_notifications"), Loc.T("manage.spending_limits_and_what_mimi_notifies"), [Preferences, PushDevices]),
        new("appearance", Loc.T("manage.appearance_and_language"), Loc.T("manage.light_dark_theme_character_voice_and"), []),
        new("graphics", Loc.T("settings.graphics"), Loc.T("settings.graphics_hint"), []),
        new("memory", Loc.T("manage.memory"), Loc.T("manage.what_mimi_remembers_about_you_shared"), [Memory]),
        new("providers", Loc.T("manage.model_providers"), Loc.T("manage.connect_claude_chatgpt_or_api_keys"), [Providers, LocalServers, Runtimes]),
        new("defaults", Loc.T("manage.default_models_and_system"), Loc.T("manage.default_models_automatic_sessions_time"), [General, Grants]),
        new("system", Loc.T("manage.storage_and_connections"), Loc.T("manage.this_computer_the_windows_app_tunnel"), [Tunnel]),
        new("backup", Loc.T("manage.backup_restore_data"), Loc.T("manage.a_copy_of_mimis_data_to"), [Backups]),
    ]);
    public static IReadOnlyList<PageTab> SettingsTabs => wordsSettingsTabs.Value;

    private static readonly PerLanguage<PageTab> wordsAgentPage = new(() => new("agents", Loc.T("common.assistants"), Agents.Lead, [Agents, AgentPresets]));
    public static PageTab AgentPage => wordsAgentPage.Value;
    private static readonly PerLanguage<PageTab> wordsWorkflowPage = new(() => new("workflows", "Workflow", Workflows.Lead, [Workflows]));
    public static PageTab WorkflowPage => wordsWorkflowPage.Value;
    private static readonly PerLanguage<PageTab> wordsOverseerPage = new(() => new("overseer", "AI Overseer", Overseer.Lead, [Overseer]));
    public static PageTab OverseerPage => wordsOverseerPage.Value;
}
