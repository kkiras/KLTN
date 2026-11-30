# Ubuntu's minimal image has no CA bundle to bootstrap HTTPS package downloads.
FROM alpine:3.22 AS certificates

FROM ubuntu:22.04
COPY --from=certificates /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/ca-certificates.crt
RUN sed -i -E 's#http://(archive|security)\.ubuntu\.com/ubuntu#https://mirrors.edge.kernel.org/ubuntu#g' /etc/apt/sources.list \
    && printf 'Acquire::Retries "3";\nAcquire::https::Timeout "20";\n' > /etc/apt/apt.conf.d/80-ci-network \
    && apt-get update --error-on=any \
    && apt-get install -y --no-install-recommends ca-certificates libatomic1 libgcc-s1 libstdc++6 \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --create-home --uid 10001 gameserver
WORKDIR /app
COPY --chown=gameserver:gameserver . /app/
RUN chmod +x /app/KLTNServer.x86_64
USER gameserver
EXPOSE 7777/tcp
ENTRYPOINT ["/app/KLTNServer.x86_64", "-batchmode", "-nographics", "-logFile", "-"]
