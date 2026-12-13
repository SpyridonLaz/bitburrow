"""Build tiny deterministic ONNX graphs for plumbing tests. No trained weights."""
from pathlib import Path
import struct

def var(n):
    if n < 128:
        return bytes([n])
    return bytes([128 + (n & 127)]) + var(n >> 7)

def field(key, value):
    if isinstance(value, int):
        return var(8*key) + var(value)
    if isinstance(value, str):
        value = value.encode()
    return var(8*key+2) + var(len(value)) + value

def info(name, dims):
    shape = b''.join(field(1,field(1,x)) for x in dims)
    return field(1,name) + field(2,field(1,field(1,1) + field(2,shape)))

def node(op, inputs, output, attrs=b''):
    return field(1,b''.join(field(1,x) for x in inputs)+field(2,output)+field(4,op)+attrs)

def constant(name, dtype, data):
    fmt = 'q' if dtype == 7 else 'f'
    raw = struct.pack('<'+fmt*len(data),*data)
    return field(5,field(1,len(data))+field(2,dtype)+field(8,name)+field(9,raw))

def model(filename, side, dims, bias):
    attr = field(5,field(1,"keepdims")+field(3,0)+field(20,2))
    graph = node('ReduceMean',['input'],'mean',attr)
    graph += node('Mul',['mean','zero'],'neutral')
    graph += node('Add',['neutral','bias'],'sum')
    graph += node('Expand',['sum','shape'],'output')
    graph += field(2,'test') + constant('zero',1,[0])+constant('shape',7,dims) + constant('bias',1,bias)
    graph += field(11,info('input',[1,3,side,side])) + field(12,info('output',dims))
    Path(__file__).with_name(filename).write_bytes(field(1,10 if side==384 else 8)+field(7,graph)+field(8,field(2,17)))

model('safe.fixture',384,[1,2],[-8,8])
model('flag.fixture',384,[1,2],[8,-8])
model('object.fixture',640,[1,8400,85],[0])

