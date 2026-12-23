/*
 * Ping gecisi: hev-socks5-tunnel ICMP tasimaz, VPN acikken ping atan her uygulama %100 kayip gorurdu.
 * lwip'in icmp_input'u baglayicinin --wrap secenegiyle buraya yonlendirilir (Android.mk). Yanki istegi, Java'nin actigi
 * ve tunel disina aldigi ping soketinden (SOCK_DGRAM + IPPROTO_ICMP, root gerekmez) gercek hedefe gider; gelen cevap
 * IP paketi olarak VPN arayuzune yazilir. Yani gorunen sure ve kayip hattin gercegidir.
 */
#include <jni.h>
#include <errno.h>
#include <poll.h>
#include <pthread.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>
#include <arpa/inet.h>
#include <sys/socket.h>

#include "lwip/ip4.h"
#include "lwip/ip.h"
#include "lwip/pbuf.h"
#include "lwip/netif.h"

#define ICMP_HDR 8
#define IP_HDR 20
#define MAX_ICMP 2048
#define SLOTS 256

/* Cekirdek ping soketinde kimligi kendi numarasiyla degistirir; geri donuste asil kimlik ve soran adres buradan bulunur. */
struct slot
{
    uint32_t src, dst;
    uint16_t id, seq;
    int used;
};

static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static struct slot slots[SLOTS];
static int sock_fd = -1, tun_fd = -1;
static int stop_pipe[2] = { -1, -1 };
static pthread_t reader;
static int running;

static uint16_t
checksum (const uint8_t *d, size_t len)
{
    uint32_t sum = 0;
    size_t i;

    for (i = 0; i + 1 < len; i += 2)
        sum += (uint32_t)d[i] << 8 | d[i + 1];
    if (len & 1)
        sum += (uint32_t)d[len - 1] << 8;
    while (sum >> 16)
        sum = (sum & 0xffff) + (sum >> 16);
    return (uint16_t)~sum;
}

static void
put16 (uint8_t *p, uint16_t v)
{
    p[0] = v >> 8;
    p[1] = v & 0xff;
}

void __wrap_icmp_input (struct pbuf *p, struct netif *inp);

/* p: ICMP basligindan baslar; IP basligi ip4_current_header() ile okunur. Paketi birakmak bize ait. */
void
__wrap_icmp_input (struct pbuf *p, struct netif *inp)
{
    uint8_t b[MAX_ICMP];
    struct sockaddr_in to = { .sin_family = AF_INET };
    struct slot *s;
    uint16_t seq;

    (void)inp;
    if (p->tot_len < ICMP_HDR || p->tot_len > sizeof (b))
        goto out;
    pbuf_copy_partial (p, b, p->tot_len, 0);
    if (b[0] != 8 || b[1] != 0)
        goto out;

    to.sin_addr.s_addr = ip4_addr_get_u32 (ip4_current_dest_addr ());
    seq = (uint16_t)(b[6] << 8 | b[7]);

    pthread_mutex_lock (&lock);
    if (sock_fd >= 0) {
        s = &slots[(seq ^ ntohl (to.sin_addr.s_addr)) & (SLOTS - 1)];
        s->src = ip4_addr_get_u32 (ip4_current_src_addr ());
        s->dst = to.sin_addr.s_addr;
        s->id = (uint16_t)(b[4] << 8 | b[5]);
        s->seq = seq;
        s->used = 1;
        sendto (sock_fd, b, p->tot_len, MSG_DONTWAIT | MSG_NOSIGNAL, (struct sockaddr *)&to, sizeof (to));
    }
    pthread_mutex_unlock (&lock);
out:
    pbuf_free (p);
}

static void
deliver (uint8_t *pkt, ssize_t len, uint32_t from)
{
    uint8_t *icmp = pkt + IP_HDR;
    uint16_t seq = (uint16_t)(icmp[6] << 8 | icmp[7]);
    struct slot *s = &slots[(seq ^ ntohl (from)) & (SLOTS - 1)];
    uint32_t src = 0;
    uint16_t id = 0;
    ssize_t n;

    pthread_mutex_lock (&lock);
    if (s->used && s->seq == seq && s->dst == from) {
        s->used = 0;
        src = s->src;
        id = s->id;
    }
    pthread_mutex_unlock (&lock);
    if (!src)
        return;

    put16 (icmp + 4, id);
    put16 (icmp + 2, 0);
    put16 (icmp + 2, checksum (icmp, len));

    memset (pkt, 0, IP_HDR);
    pkt[0] = 0x45;
    put16 (pkt + 2, (uint16_t)(IP_HDR + len));
    pkt[6] = 0x40; /* DF */
    pkt[8] = 64;
    pkt[9] = IPPROTO_ICMP;
    memcpy (pkt + 12, &from, 4);
    memcpy (pkt + 16, &src, 4);
    put16 (pkt + 10, checksum (pkt, IP_HDR));
    n = write (tun_fd, pkt, IP_HDR + len);
    (void)n;
}

static void *
reader_main (void *arg)
{
    uint8_t pkt[IP_HDR + MAX_ICMP];
    struct pollfd p[2] = { { .fd = sock_fd, .events = POLLIN }, { .fd = stop_pipe[0], .events = POLLIN } };

    (void)arg;
    for (;;) {
        struct sockaddr_in from;
        socklen_t flen = sizeof (from);
        ssize_t n;

        if (poll (p, 2, -1) < 0 && errno != EINTR)
            break;
        if (p[1].revents)
            break;
        if (!p[0].revents)
            continue;
        n = recvfrom (p[0].fd, pkt + IP_HDR, MAX_ICMP, MSG_DONTWAIT, (struct sockaddr *)&from, &flen);
        if (n >= ICMP_HDR && pkt[IP_HDR] == 0)
            deliver (pkt, n, from.sin_addr.s_addr);
        else if (n < 0 && errno != EAGAIN && errno != EINTR)
            usleep (20000); /* hat yok gibi anlik hata: donup durma */
    }
    return NULL;
}

/* sock: korunmus ping soketi (sahipligi buraya gecer), tun: VPN arayuzu (sahibi Java) */
JNIEXPORT jboolean JNICALL
Java_com_xyron_xrnet_core_Ping_nativeStart (JNIEnv *env, jclass cls, jint sock, jint tun)
{
    (void)env;
    (void)cls;
    if (running || pipe (stop_pipe) < 0) {
        close (sock);
        return JNI_FALSE;
    }
    pthread_mutex_lock (&lock);
    memset (slots, 0, sizeof (slots));
    sock_fd = sock;
    tun_fd = tun;
    pthread_mutex_unlock (&lock);
    running = pthread_create (&reader, NULL, reader_main, NULL) == 0;
    if (!running) {
        pthread_mutex_lock (&lock);
        sock_fd = -1;
        pthread_mutex_unlock (&lock);
        close (sock);
        close (stop_pipe[0]);
        close (stop_pipe[1]);
    }
    return running ? JNI_TRUE : JNI_FALSE;
}

/* VPN arayuzu kapatilmadan once cagrilir: is parcacigi bitmeden donmez, kapanmis fd'ye yazilmaz. */
JNIEXPORT void JNICALL
Java_com_xyron_xrnet_core_Ping_nativeStop (JNIEnv *env, jclass cls)
{
    int fd;
    ssize_t n;

    (void)env;
    (void)cls;
    if (!running)
        return;
    n = write (stop_pipe[1], "x", 1);
    (void)n;
    pthread_join (reader, NULL);
    pthread_mutex_lock (&lock);
    fd = sock_fd;
    sock_fd = -1;
    tun_fd = -1;
    pthread_mutex_unlock (&lock);
    close (fd);
    close (stop_pipe[0]);
    close (stop_pipe[1]);
    running = 0;
}
