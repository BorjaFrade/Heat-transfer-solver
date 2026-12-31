#!/usr/bin/env python3
"""Reference temperatures for the HotSlab test, from an unrelated method.

A 100 mm wall at 1000 °C cools for 1800 s by radiation and convection on one
side. Its conductivity and heat capacity change with temperature. Space uses
Chebyshev collocation and time the Radau integrator of SciPy, so the result
shares neither the mesh nor the integrators of HeatSim.

Run `python3 app/docs/validation/hot_slab.py` with NumPy and SciPy.
"""
import numpy as np
from scipy.integrate import solve_ivp
L=.1; rho=7850; T0=1000.; Tinf=20.; h=25.; eps=.8; s=5.670374419e-8; tend=1800
k=lambda T:50-25*T/1000
c=lambda T:450+400*T/1000
def cheb(N):
    x=np.cos(np.pi*np.arange(N+1)/N); w=np.r_[2,np.ones(N-1),2]*(-1.)**np.arange(N+1)
    X=np.tile(x,(N+1,1)).T; dX=X-X.T; D=np.outer(w,1/w)/(dX+np.eye(N+1)); return x,D-np.diag(D.sum(1))
def run(N,tol):
    x,D=cheb(N); X=(1-x)/2*L; D=-D*2/L   # X from 0 to L
    last=[1000.,1000.]
    def full(u):
        T=np.empty(N+1); T[1:-1]=u; a,b=last
        for _ in range(50):
            T[0]=a;T[-1]=b
            g0=D[0]@T; g1=D[-1]@T
            F=np.array([k(a)*g0-h*(a-Tinf)-eps*s*((a+273.15)**4-(Tinf+273.15)**4), g1])
            J=np.array([[-.025*g0+k(a)*D[0,0]-h-4*eps*s*(a+273.15)**3,k(a)*D[0,-1]],[D[-1,0],D[-1,-1]]])
            d=np.linalg.solve(J,F); a-=d[0]; b-=d[1]
            if abs(d).max()<1e-12: break
        last[0],last[1]=a,b
        T[0]=a;T[-1]=b; return T
    def f(t,u):
        T=full(u); return (D@(k(T)*(D@T)))[1:-1]/(rho*c(T[1:-1]))
    r=solve_ivp(f,(0,tend),np.full(N-1,T0),method='Radau',rtol=tol,atol=tol*10)
    T=full(r.y[:,-1])
    w=(-1.)**np.arange(N+1); w[0]/=2; w[-1]/=2
    def at(p):
        q=w/(p-X); return (q@T)/q.sum()
    return [at(p) for p in (.01,.05 + 1e-9,.09)]
for N,t in ((24,1e-9),(36,1e-10),(48,1e-11)):
    print(N+1,"points:",*(f"{v:.7f}" for v in run(N,t)),"°C at 10, 50 and 90 mm")
