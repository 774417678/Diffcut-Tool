package io.diffcut.mobile;

import java.io.IOException;
import java.util.Arrays;

/** Small aPLib decoder used by Enigma Virtual Box archives. */
final class Aplib {
    private Aplib() { }

    static byte[] decompress(byte[] source) throws IOException {
        Decoder d = new Decoder(source);
        Buffer out = new Buffer();
        out.write(d.byteAt());
        boolean pair = true;
        int lastOffset = 0;
        while (true) {
            int kind = d.setBits(3);
            if (kind == 0) {
                out.write(d.byteAt());
                pair = true;
            } else if (kind == 1) {
                int b = d.variableNumber() - 2;
                int offset;
                int length;
                if (b == 0 && pair) {
                    offset = lastOffset;
                    length = d.variableNumber();
                } else {
                    if (pair) b--;
                    offset = (b << 8) + d.byteAt();
                    length = d.variableNumber();
                    if (offset < 0x80 || offset >= 0x7D00) length += 2;
                    else if (offset >= 0x500) length += 1;
                }
                lastOffset = offset;
                out.copy(offset, length);
                pair = false;
            } else if (kind == 2) {
                int b = d.byteAt();
                if (b <= 1) break;
                out.copy(b >> 1, 2 + (b & 1));
                lastOffset = b >> 1;
                pair = false;
            } else {
                int offset = d.fixedNumber(4);
                if (offset != 0) out.copy(offset, 1);
                else out.write(0);
                pair = true;
            }
        }
        return out.toByteArray();
    }

    private static final class Buffer {
        private byte[] data = new byte[4096];
        private int size;

        void ensure(int extra) {
            int need = size + extra;
            if (need > data.length) data = Arrays.copyOf(data, Math.max(need, data.length * 2));
        }

        void write(int value) {
            ensure(1);
            data[size++] = (byte) value;
        }

        void copy(int offset, int length) throws IOException {
            if (offset <= 0 || offset > size) throw new IOException("aPLib offset out of range");
            for (int i = 0; i < length; i++) write(data[size - offset]);
        }

        byte[] toByteArray() { return Arrays.copyOf(data, size); }
    }

    private static final class Decoder {
        private final byte[] data;
        private int position;
        private int currentBit;
        private int tag;

        Decoder(byte[] data) { this.data = data; }

        int byteAt() throws IOException {
            if (position >= data.length) throw new IOException("aPLib input ended early");
            return data[position++] & 0xff;
        }

        int bit() throws IOException {
            if (currentBit != 0) currentBit--;
            else {
                currentBit = 7;
                tag = byteAt();
            }
            int value = (tag >> 7) & 1;
            tag <<= 1;
            return value;
        }

        int fixedNumber(int bits) throws IOException {
            int value = 0;
            for (int i = 0; i < bits; i++) value = (value << 1) + bit();
            return value;
        }

        int variableNumber() throws IOException {
            int value = (1 << 1) + bit();
            while (bit() != 0) value = (value << 1) + bit();
            return value;
        }

        int setBits(int maximum) throws IOException {
            int count = 0;
            while (count < maximum && bit() == 1) count++;
            return count;
        }
    }
}
