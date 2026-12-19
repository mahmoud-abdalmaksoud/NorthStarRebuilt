#!/bin/sh
set -eu

if [ "${ASPNETCORE_ENVIRONMENT:-}" = "Development" ]; then
  echo "Applying NorthStar module migrations..."
  for module in logging auth audit catalog cart wishlist inventory orders payments; do
    attempt=1
    until dotnet /app/NorthStarRebuilt.dll "--initialize-${module}"; do
      if [ "$attempt" -ge 10 ]; then
        echo "Failed to apply migration for ${module} after ${attempt} attempts." >&2
        exit 1
      fi
      echo "Migration for ${module} failed (attempt ${attempt}/10); retrying in 3s..." >&2
      attempt=$((attempt + 1))
      sleep 3
    done
  done
  echo "All NorthStar module migrations applied."
fi

exec dotnet /app/NorthStarRebuilt.dll --urls http://0.0.0.0:8080
