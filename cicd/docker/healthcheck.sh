#!/bin/bash
# Healthy when the Server answers HTTP at all (whatever the status): it does not depend on being signed in.
exec 3<>/dev/tcp/127.0.0.1/8088 || exit 1
printf 'GET /.well-known/openid-configuration HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3
IFS= read -r -t 4 status <&3 || exit 1
case "$status" in HTTP/*) exit 0 ;; *) exit 1 ;; esac
