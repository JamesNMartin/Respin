FROM ubuntu:24.04

RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends openssh-server vsftpd samba \
 && rm -rf /var/lib/apt/lists/* \
 && useradd -m -s /bin/bash nas \
 && echo 'nas:nas-test-password' | chpasswd \
 && (echo nas-test-password; echo nas-test-password) | smbpasswd -a -s nas \
 && mkdir -p /run/sshd /var/run/vsftpd/empty /srv/media /srv/readonly \
 && chown nas:nas /srv/media \
 && ln -s /srv/media /home/nas/media \
 && ln -s /srv/readonly /home/nas/readonly

COPY vsftpd.conf /etc/vsftpd.conf
COPY smb.conf /etc/samba/smb.conf
COPY start.sh /start.sh
EXPOSE 21 22 445 21100-21119
CMD ["bash", "/start.sh"]
