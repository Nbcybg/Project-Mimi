-- Per-call detail for the model-usage history (outcome / HTTP / TTFT / request info).
-- Old rows keep NULLs and the UIs show "—"; nothing is back-filled by guessing.
ALTER TABLE usage_log ADD COLUMN http_status INTEGER;
ALTER TABLE usage_log ADD COLUMN outcome TEXT;
ALTER TABLE usage_log ADD COLUMN ttft_ms INTEGER;
ALTER TABLE usage_log ADD COLUMN reasoning_tokens INTEGER;
ALTER TABLE usage_log ADD COLUMN stop_reason TEXT;
ALTER TABLE usage_log ADD COLUMN endpoint TEXT;
ALTER TABLE usage_log ADD COLUMN method TEXT;
ALTER TABLE usage_log ADD COLUMN streaming INTEGER;
ALTER TABLE usage_log ADD COLUMN protocol TEXT;
ALTER TABLE usage_log ADD COLUMN product TEXT;
ALTER TABLE usage_log ADD COLUMN session_id TEXT;
ALTER TABLE usage_log ADD COLUMN user_agent TEXT;
ALTER TABLE usage_log ADD COLUMN location TEXT;
ALTER TABLE usage_log ADD COLUMN request_headers TEXT;
