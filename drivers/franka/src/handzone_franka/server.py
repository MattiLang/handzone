"""WebSocket transport for the driver protocol.

Exactly one client (the HANDZONe server) may be connected. The connection is
the deadman for discrete motions: if it closes or stops answering pings
(about 2 s), all motion is stopped. Jogs additionally expire on their own TTL.
"""

from __future__ import annotations

import asyncio
import logging

from websockets.asyncio.server import ServerConnection, serve

from .driver import Driver

log = logging.getLogger(__name__)

PING_INTERVAL_S = 0.5
PING_TIMEOUT_S = 1.0
# A client that stopped answering won't complete the closing handshake either. The library waits
# 10 s for it by default, and motion is stopped only after that.
CLOSE_TIMEOUT_S = 0.3


async def run(driver: Driver, host: str, port: int, started: asyncio.Event | None = None) -> None:
    async def handler(connection: ServerConnection) -> None:
        if driver.has_client:
            log.warning("Rejecting second client %s", connection.remote_address)
            await connection.close(1013, "driver already has a client")
            return
        log.info("Client connected from %s", connection.remote_address)
        await driver.attach(connection.send)
        tasks: set[asyncio.Task] = set()
        try:
            async for raw in connection:
                # Each message is handled concurrently so that a stop is never
                # queued behind the planning of an earlier command.
                task = asyncio.create_task(driver.handle(raw))
                tasks.add(task)
                task.add_done_callback(tasks.discard)
        finally:
            await driver.detach()
            for task in tasks:
                task.cancel()

    state_loop = asyncio.create_task(driver.run_state_loop())
    async with serve(handler, host, port, ping_interval=PING_INTERVAL_S, ping_timeout=PING_TIMEOUT_S,
                     close_timeout=CLOSE_TIMEOUT_S, max_size=2**20):
        log.info("Driver protocol listening on ws://%s:%d", host, port)
        if started is not None:
            started.set()
        try:
            await state_loop  # runs until the driver stops; raises RobotConnectionLost if the robot is lost
        finally:
            state_loop.cancel()
