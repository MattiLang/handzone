# Simulated FR3 driver (embedded franky-sim, MuJoCo): one container per HANDZONe virtual FR3 session.
# The HANDZONe server starts these on request, like its URSim containers (server/src/server/docker).
#   docker build -t handzone-franka-sim:dev .
#   docker run --rm -p 8765:8765 handzone-franka-sim:dev
# Simulation only: the image has no physical-robot configuration.
FROM python:3.12-slim
# pinocchio (franky-sim) needs OpenMP
RUN apt-get update && apt-get install -y --no-install-recommends libgomp1 && rm -rf /var/lib/apt/lists/*
COPY --from=ghcr.io/astral-sh/uv:0.9 /uv /usr/local/bin/uv
ENV UV_LINK_MODE=copy UV_COMPILE_BYTECODE=1 UV_PYTHON_DOWNLOADS=never PYTHONUNBUFFERED=1
WORKDIR /app
COPY pyproject.toml uv.lock README.md ./
RUN uv sync --frozen --no-dev --extra sim --no-install-project
COPY src ./src
COPY config/simulation-docker.toml ./config/
RUN uv sync --frozen --no-dev --extra sim && useradd --system driver
USER driver
EXPOSE 8765
CMD ["/app/.venv/bin/handzone-franka", "--config", "/app/config/simulation-docker.toml"]
