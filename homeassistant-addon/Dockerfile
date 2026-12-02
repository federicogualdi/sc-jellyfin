# Build with the REPOSITORY ROOT as context (needs ../catalog-service):
#   docker build -f homeassistant-addon/Dockerfile \
#     --build-arg BUILD_FROM=ghcr.io/home-assistant/amd64-base-python:3.12-alpine3.20 .
# CI does this and publishes the image referenced by `image:` in config.yaml.
ARG BUILD_FROM
FROM ${BUILD_FROM}
WORKDIR /srv
COPY catalog-service/requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt
COPY catalog-service/app ./app
COPY homeassistant-addon/rootfs /
