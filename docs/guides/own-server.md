# Your own Bitcoin or Litecoin server

To read a balance, a wallet has to name your addresses to some server. If you run that server, nobody else
sees them. Noro reads Bitcoin and Litecoin from an **Electrum server** (Fulcrum, electrs, ElectrumX) or from an
**Esplora** API.

<!-- TOC -->
- [What you need](#what-you-need)
- [Set up the server](#set-up-the-server)
- [Point Noro at it](#point-noro-at-it)
- [A certificate you made yourself](#a-certificate-you-made-yourself)
- [What Noro checks](#what-noro-checks)
- [What still goes elsewhere](#what-still-goes-elsewhere)
<!-- /TOC -->

---

## What you need

A full, unpruned node (Bitcoin Core or Litecoin Core), and an Electrum server program that reads from it.

| Program | Coins | The node needs |
|---|---|---|
| [Fulcrum](https://github.com/cculianu/Fulcrum) | BTC, LTC | `txindex=1`, no pruning |
| [electrs](https://github.com/romanz/electrs) | BTC | `rest=1`, no pruning |

The first sync of the node and then of the server takes from hours to days, and the full chain needs hundreds of
gigabytes for Bitcoin.

## Set up the server

An example for Fulcrum on the same machine as Bitcoin Core. In `bitcoin.conf`:

```ini
server=1
txindex=1
rpcuser=fulcrum
rpcpassword=a-long-random-password
```

In `fulcrum.conf`:

```ini
datadir = /var/lib/fulcrum
bitcoind = 127.0.0.1:8332
rpcuser = fulcrum
rpcpassword = a-long-random-password
tcp = 127.0.0.1:50001
```

This answers only programs on the same machine. For the wallet on another device, choose one:

- **A Tor onion service** (works from anywhere, no certificate, no open port). In `torrc`:

  ```ini
  HiddenServiceDir /var/lib/tor/fulcrum/
  HiddenServicePort 50001 127.0.0.1:50001
  ```

  The address is in `/var/lib/tor/fulcrum/hostname`.
- **TLS on your network.** Make a certificate, then add the three lines below to `fulcrum.conf`:

  ```bash
  openssl req -x509 -newkey rsa:2048 -nodes -days 3650 -subj "/CN=fulcrum" -keyout key.pem -out cert.pem
  ```

  ```ini
  ssl = 0.0.0.0:50002
  cert = /path/to/cert.pem
  key = /path/to/key.pem
  ```

## Point Noro at it

1. Open **Settings → Privacy → Where each chain is read from** and pick **BTC** or **LTC**.
2. Type the address under **Your own server**:

   | Where the server is | Address |
   |---|---|
   | This computer | `tcp://127.0.0.1:50001` |
   | An onion service (Tor must be on) | `tcp://youraddress.onion:50001` |
   | Another machine, with TLS | `ssl://192.168.1.20:50002` |
   | An Esplora API | `https://host/api` |

3. Press **Test server**. It asks for the newest block and sends no address.
4. Press **Use this server**.

Plain `tcp://` to another machine is refused, as `http://` is: your addresses would cross the network in the clear.

## A certificate you made yourself

No system trusts a certificate you signed yourself, so **Test server** refuses it and shows its SHA-256. Compare
that with the certificate on the server:

```bash
openssl x509 -in cert.pem -noout -fingerprint -sha256
```

`openssl` puts a colon between each pair of digits; leave those out. If the two match, add the value to the address:

```
ssl://192.168.1.20:50002/sha256:<the 64 digits>
```

Noro then accepts that one certificate and no other. If they do not match, something between you and your server is
answering in its place: do not add it.

## What Noro checks

- The server must hold the first block of the right network. A Litecoin server set for Bitcoin is refused, not read
  as an empty wallet.
- Every transaction must hash to the id Noro asked for.
- The amounts of unspent coins are taken from the server, as from any explorer.
- If your server does not answer, the balance reads as unknown. Noro never falls back to a public server.

## What still goes elsewhere

Prices come from public price services. With Tor on, a Bitcoin or Litecoin payment is first handed to one random node of the
network over its own circuit, and to your server only if that fails (**Settings → Privacy** can turn this off). The
full list is in **Settings → Privacy → Who this wallet talks to**.

---

📖 [User guides](README.md) · [Documentation Index](../INDEX.md)
