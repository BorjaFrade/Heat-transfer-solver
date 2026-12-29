# Material data

The library is a JSON array. This example uses a constant-property
grease model. A reference temperature labels the data and does not
change the coefficients during a run.

```json
[
  {
    "name": "Thermal grease",
    "conductivity": 1,
    "density": 2000,
    "specific_heat": 1500,
    "color": "#97B4BF",
    "reference_c": 20,
    "source": "Energies 13 (2020) 557, section 3 example, https://doi.org/10.3390/en13030557"
  }
]
```

Conductivity is in W/(m·K), density in kg/m³, specific heat in J/(kg·K)
and reference temperature in °C. Volumetric heat capacity is density
times specific heat. Colors are display choices. These are engineering
examples. Check the grade, direction, moisture and temperature against
your supplier's data before using them for a particular part.

## Sources consulted

- [Incropera et al., Fundamentals of Heat and Mass Transfer, 6th ed., Appendix A](https://ndl.ethernet.edu.et/bitstream/123456789/88011/48/Frank%20P%20Incropera%20Fundamentals%20of%20heat%20and%20mass%20transfer%20%202007.pdf).
  A.1 supplies the metal data for plain carbon steel, aluminum, 2024-T6, copper,
  brass and phosphor bronze. A.3 supplies both glasses, softwood,
  hardwood, cork, expanded polystyrene and glass fiber. Reference
  temperature 300 K (26.85 °C).
- [Moran et al., Engineering Thermodynamics, 9th ed., A-19](https://engineering.purdue.edu/ME300/Spring%202020/ME%20300%20Property%20Table%209ed.pdf#page=36)
  gives AISI 302 and stone-mix concrete at 300 K. Specific heats
  were converted from kJ/(kg·K).
- MakeItFrom lists [gray iron](https://www.makeitfrom.com/material-properties/Grey-Cast-Iron),
  [ASTM B817 titanium](https://www.makeitfrom.com/material-properties/ASTM-B817-Type-I-Grade-2-Class-A-Titanium),
  [ABS](https://www.makeitfrom.com/material-properties/Unfilled-ABS)
  and [polycarbonate](https://www.makeitfrom.com/material-properties/Unfilled-PC).
  Densities were converted from g/cm³.
- [COMSOL Circuit Board, Table 1](https://cds.comsol.com/model/download/35640/circuit_board.pdf)
  supplies isotropic FR-4 and silicon. The [Energies 13, 557 example](https://www.mdpi.com/1996-1073/13/3/557)
  supplies thermal grease with the 1 W/(m·K) option. The MakeItFrom
  and model entries use 20 °C as an assumed nominal reference. The
  cited values do not establish a measurement at that exact temperature.

## Historical definitions

The first three entries retain [HeatSim's original constants](../src/HeatEditor.Core/Solver.cs).
Steel, Copper and Aluminum have k of 45, 400 and 205 W/(m·K) and
volumetric capacities of 3.75, 3.45 and 2.42 MJ/(m³·K), respectively.
The density is from A.1 (plain carbon steel and pure metals). The displayed
specific heat is the historical volumetric capacity divided by this
density. The solver keeps the exact historical capacity. A legacy
user-defined material retains the supplied properties with a nominal
20 °C reference and a default display color.
