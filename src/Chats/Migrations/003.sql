-- Keep the operator's periodic pending scan independent of settled history.
CREATE INDEX request_state_created ON requests(state,created)
WHERE state='active' OR state='pending';
