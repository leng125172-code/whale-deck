FROM ubuntu@sha256:008173c23f95b170204355c12626cb5a965d779a7e1283b09e9cffbb1bf33ca3

ADD --chown=0:0 cpython.tar.gz /opt/whaledeck/
RUN --mount=type=bind,source=wheels,target=/wheels \
    --mount=type=bind,source=requirements.txt,target=/requirements.txt \
    /opt/whaledeck/python/bin/python3 -I -B -m pip --isolated install \
        --no-index --find-links=/wheels --require-hashes --only-binary=:all: \
        --no-compile --no-cache-dir -r /requirements.txt && \
    /opt/whaledeck/python/bin/python3 -I -B -m pip --isolated check && \
    ln -s /opt/whaledeck/python/bin/python3 /usr/local/bin/python3

WORKDIR /work
USER 10001:10001
ENTRYPOINT ["/usr/local/bin/python3"]
