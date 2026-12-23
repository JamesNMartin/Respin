#!/bin/bash
sed -i 's/^#\?PasswordAuthentication.*/PasswordAuthentication yes/' /etc/ssh/sshd_config
if [ "$KEYBOARD_ONLY" = 1 ]; then
  sed -i 's/^PasswordAuthentication.*/PasswordAuthentication no/; s/^#\?KbdInteractiveAuthentication.*/KbdInteractiveAuthentication yes/' /etc/ssh/sshd_config
fi
if [ -n "$PUBLIC_KEY" ]; then
  mkdir -p /home/nas/.ssh
  echo "$PUBLIC_KEY" > /home/nas/.ssh/authorized_keys
  chown -R nas:nas /home/nas/.ssh
  chmod 700 /home/nas/.ssh
  chmod 600 /home/nas/.ssh/authorized_keys
fi
/usr/sbin/sshd
smbd --daemon --no-process-group
vsftpd /etc/vsftpd.conf &
wait
